using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.Processes;
using Tomlyn;
using Tomlyn.Model;

namespace LunaDesktopSetup.Core.Tests;

public sealed class DesktopSetupServiceTests
{
    [Fact]
    public async Task DetectAsync_NewInstallation_IsReadOnlyAndReportsBundledVersion()
    {
        using var environment = new SetupTestEnvironment();
        var service = environment.CreateService();
        var before = Directory.GetFiles(environment.Root, "*", SearchOption.AllDirectories);

        var state = await service.DetectAsync(CancellationToken.None);

        Assert.Equal("26.1106.6628.0", state.Desktop?.Version);
        Assert.Equal(environment.Paths.CodexHome, state.CodexHome);
        Assert.False(state.Provider.IsConfigured);
        Assert.False(state.Provider.HasSavedKey);
        Assert.False(state.PrivateProfile.Exists);
        Assert.False(state.Plugin.IsInstalled);
        Assert.Equal("0.3.0", state.Plugin.AvailableVersion);
        Assert.False(state.DesktopRunning);
        Assert.Equal(before, Directory.GetFiles(environment.Root, "*", SearchOption.AllDirectories));
        Assert.False(Directory.Exists(environment.Paths.WorkingDirectory));
        Assert.Empty(environment.ProcessRunner.Calls);
        Assert.Empty(environment.HttpHandler.Requests);
    }

    [Fact]
    public async Task DetectAndInstallAsync_ZipWithWindowsSeparators_RecognizesAndInstallsPortablePayload()
    {
        using var environment = new SetupTestEnvironment(true);
        var service = environment.CreateService();

        var state = await service.DetectAsync(CancellationToken.None);

        Assert.Equal("0.3.0", state.Plugin.AvailableVersion);
        Assert.False(Directory.Exists(environment.Paths.WorkingDirectory));

        var result = await service.InstallPluginAsync(new DesktopSetupRequest("https://provider.example", "plugin-key", false, false), CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.True(result.PluginInstalled);
        Assert.True(File.Exists(Path.Combine(environment.Paths.PackageRoot, "0.3.0", "marketplace", "plugins", "custom-provider-limits", "bin", "OpencodeEtProxy.exe")));
        Assert.Empty(Directory.GetFiles(environment.Paths.PackageRoot, "node.exe", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task DetectAsync_ExistingProviderPrivateProfileAndCachedPlugin_ReportsSeparateStates()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "main-saved-key");
        environment.WritePrivateProfile("https://limits.example.test", "private-saved-key");
        environment.WriteMarketplaceRegistration(false, true);
        var cachedPlugin = Path.Combine(environment.Paths.CodexHome, "plugins", "cache", "custom-provider-local", "custom-provider-limits", "0.1.4");
        Directory.CreateDirectory(cachedPlugin);
        File.WriteAllText(Path.Combine(cachedPlugin, "plugin.json"), "{\"name\":\"custom-provider-limits\",\"version\":\"0.1.4\"}");
        environment.ProcessChecker.Running = true;

        var state = await environment.CreateService().DetectAsync(CancellationToken.None);

        Assert.True(state.Provider.IsConfigured);
        Assert.True(state.Provider.IsActive);
        Assert.True(state.Provider.HasSavedKey);
        Assert.Contains("old.example.test", state.Provider.BaseUrl);
        Assert.True(state.PrivateProfile.HasSavedKey);
        Assert.Contains("limits.example.test", state.PrivateProfile.BaseUrl);
        Assert.True(state.Plugin.IsInstalled);
        Assert.Equal("0.1.4", state.Plugin.InstalledVersion);
        Assert.Equal("0.3.0", state.Plugin.AvailableVersion);
        Assert.True(state.DesktopRunning);
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task DetectAsync_CachedPluginWithoutRegistration_DoesNotReportInstalled()
    {
        using var environment = new SetupTestEnvironment();
        var cachedPlugin = Path.Combine(environment.Paths.CodexHome, "plugins", "cache", "custom-provider-local", "custom-provider-limits", "0.1.4");
        Directory.CreateDirectory(cachedPlugin);
        File.WriteAllText(Path.Combine(cachedPlugin, "plugin.json"), "{\"name\":\"custom-provider-limits\",\"version\":\"0.1.4\"}");

        var state = await environment.CreateService().DetectAsync(CancellationToken.None);

        Assert.False(state.Plugin.IsInstalled);
        Assert.Null(state.Plugin.InstalledVersion);
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task DetectAsync_LegacySourceAndCachedManifest_ReportsInstalledUiPluginVersion()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "saved-key");
        var marketplace = environment.WriteMarketplaceRegistration(false, true);
        var sourcePlugin = Path.Combine(marketplace, "plugins", "custom-provider-limits");
        File.Delete(Path.Combine(sourcePlugin, "plugin.json"));
        var legacySource = Path.Combine(sourcePlugin, ".codex-plugin");
        var legacyCache = Path.Combine(environment.Paths.CodexHome, "plugins", "cache", "custom-provider-local", "custom-provider-limits", "0.1.3", ".codex-plugin");
        Directory.CreateDirectory(legacySource);
        Directory.CreateDirectory(legacyCache);
        var manifest = "{\"name\":\"custom-provider-limits\",\"version\":\"0.1.3\"}";
        File.WriteAllText(Path.Combine(legacySource, "plugin.json"), manifest);
        File.WriteAllText(Path.Combine(legacyCache, "plugin.json"), manifest);

        var state = await environment.CreateService().DetectAsync(CancellationToken.None);

        Assert.True(state.Plugin.IsInstalled);
        Assert.Equal("0.1.3", state.Plugin.InstalledVersion);
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task DetectAsync_RegisteredSourceVersion_PrefersItOverNewerUnselectedCache()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "saved-key");
        environment.WriteMarketplaceRegistration(false, true);
        foreach (var version in new[] { "0.1.4", "0.2.0" })
        {
            var cachedPlugin = Path.Combine(environment.Paths.CodexHome, "plugins", "cache", "custom-provider-local", "custom-provider-limits", version);
            Directory.CreateDirectory(cachedPlugin);
            File.WriteAllText(Path.Combine(cachedPlugin, "plugin.json"), JsonSerializer.Serialize(new { name = "custom-provider-limits", version }));
        }

        var state = await environment.CreateService().DetectAsync(CancellationToken.None);

        Assert.True(state.Plugin.IsInstalled);
        Assert.Equal("0.1.4", state.Plugin.InstalledVersion);
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task DetectAndInstallAsync_ExtendedWindowsSourcePath_ResolvesRelativePluginLocation()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "saved-key");
        var previousSource = environment.WriteMarketplaceRegistration(false, true);
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var config = Toml.ToModel(File.ReadAllText(configPath));
        ((TomlTable)((TomlTable)config["marketplaces"])["custom-provider-local"])["source"] = "\\\\?\\" + previousSource;
        File.WriteAllText(configPath, Toml.FromModel(config), new UTF8Encoding(false));
        var cachedPlugin = Path.Combine(environment.Paths.CodexHome, "plugins", "cache", "custom-provider-local", "custom-provider-limits", "0.1.4");
        Directory.CreateDirectory(cachedPlugin);
        File.WriteAllText(Path.Combine(cachedPlugin, "plugin.json"), "{\"name\":\"custom-provider-limits\",\"version\":\"0.1.4\"}");
        var service = environment.CreateService();

        var state = await service.DetectAsync(CancellationToken.None);

        Assert.True(state.Plugin.IsInstalled);
        Assert.Equal("0.1.4", state.Plugin.InstalledVersion);

        var result = await service.InstallPluginAsync(new DesktopSetupRequest("https://provider.example", "plugin-key", false, false), CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.True(result.PluginInstalled);
        Assert.Contains(environment.ProcessRunner.Calls, call => call.Arguments.Take(3).SequenceEqual(["plugin", "marketplace", "remove"]));
    }

    [Fact]
    public async Task VerifyAsync_WhileDesktopRuns_ChecksLimitsAndVisibleModelCatalogWithoutWriting()
    {
        using var environment = new SetupTestEnvironment();
        environment.ProcessChecker.Running = true;
        environment.HttpHandler.CatalogResponse = """
            {"models":[
                {"slug":"gpt-6.3-astra","visibility":"list","supported_in_api":true},
                {"slug":"hidden","visibility":"hide","supported_in_api":true},
                {"slug":"chatgpt-only","visibility":"list","supported_in_api":false}
            ]}
            """;
        var request = new DesktopSetupRequest("https://provider.example/team", "verification-key", false, true);

        var result = await environment.CreateService().VerifyAsync(request, CancellationToken.None);

        Assert.True(result.Success);
        Assert.True(result.ConnectionVerified);
        Assert.False(result.ProviderApplied);
        Assert.False(result.PrivateProfileApplied);
        Assert.False(result.PluginInstalled);
        Assert.Equal(["https://provider.example/team/v1/usage", "https://provider.example/team/backend-api/codex/models"], environment.HttpHandler.Requests.Select(uri => uri.AbsoluteUri));
        Assert.Equal(["verification-key", "verification-key"], environment.HttpHandler.Keys);
        Assert.Contains("Доступных моделей Codex: 1.", result.Message);
        Assert.Contains("GPT-6.3 Astra доступна", result.Message);
        Assert.DoesNotContain("verification-key", result.Message);
        Assert.False(Directory.Exists(environment.Paths.CodexHome));
        Assert.False(Directory.Exists(environment.Paths.PrivateProfileHome));
        Assert.False(Directory.Exists(environment.Paths.WorkingDirectory));
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"models":[{"slug":"gpt-6.3-astra","visibility":"hide","supported_in_api":true}]}""", true, "GPT-6.3 Astra отсутствует")]
    [InlineData(HttpStatusCode.OK, """{"data":[]}""", false, "формате, который Codex не поддерживает")]
    [InlineData(HttpStatusCode.Forbidden, "secret response body", false, "отклонил этот ключ для каталога")]
    public async Task VerifyAsync_ReportsCatalogResultsSeparatelyFromUsage(HttpStatusCode status, string body, bool success, string message)
    {
        using var environment = new SetupTestEnvironment();
        environment.HttpHandler.CatalogStatusCode = status;
        environment.HttpHandler.CatalogResponse = body;

        var result = await environment.CreateService().VerifyAsync(new DesktopSetupRequest("https://provider.example", "verification-key", false, false), CancellationToken.None);

        Assert.Equal(success, result.Success);
        Assert.True(result.ConnectionVerified);
        Assert.Contains(message, result.Message);
        Assert.DoesNotContain("secret response body", result.Message);
    }

    [Fact]
    public async Task ApplyAsync_UpdatesExistingLoopbackCatalogWithoutChangingSavedModel()
    {
        const string endpoint = "http://localhost:2455";
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider(endpoint, "saved-key");
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var legacyConfig = File.ReadAllLines(configPath).Where(line => !line.StartsWith("model_catalog_url", StringComparison.Ordinal));
        File.WriteAllLines(configPath, legacyConfig);
        var service = environment.CreateService();

        Assert.True((await service.DetectAsync(CancellationToken.None)).Provider.NeedsCatalogUpgrade);
        var result = await service.ApplyAsync(new DesktopSetupRequest(endpoint, "", true, false), CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.False((await service.DetectAsync(CancellationToken.None)).Provider.NeedsCatalogUpgrade);
        var config = Toml.ToModel(File.ReadAllText(configPath));
        var provider = (TomlTable)((TomlTable)config["model_providers"])["codex-lb"];
        Assert.Equal("http://localhost:2455/backend-api/codex/models", provider["model_catalog_url"]);
        Assert.Equal("custom-model", config["model"]);
    }

    [Fact]
    public async Task ApplyAsync_WithSavedKeyAndPluginDisabled_MigratesProviderAndPreservesPreferences()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "saved-key");
        var request = new DesktopSetupRequest("https://provider.example", "", true, false);

        var result = await environment.CreateService().ApplyAsync(request, CancellationToken.None);

        Assert.True(result.Success);
        Assert.True(result.ProviderApplied);
        Assert.True(result.ConnectionVerified);
        Assert.False(result.PluginInstalled);
        Assert.False(result.PrivateProfileApplied);
        var config = Toml.ToModel(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, "config.toml")));
        Assert.Equal("custom-model", config["model"]);
        Assert.Equal("high", config["model_reasoning_effort"]);
        Assert.Equal(true, config["unrelated"]);
        Assert.Equal("codex-lb", config["model_provider"]);
        var provider = (TomlTable)((TomlTable)config["model_providers"])["codex-lb"];
        Assert.Equal("https://provider.example/backend-api/codex", provider["base_url"]);
        var dotenv = File.ReadAllText(Path.Combine(environment.Paths.CodexHome, ".env"));
        Assert.Equal("saved-key", new CodexEnvEditor().GetApiKey(dotenv));
        Assert.Contains("OTHER_KEY=\"unchanged\"", dotenv);
        Assert.False(Directory.Exists(environment.Paths.PrivateProfileHome));
        Assert.Empty(environment.ProcessRunner.Calls);
        Assert.Equal(new[] { "saved-key", "saved-key" }, environment.HttpHandler.Keys);
    }

    [Fact]
    public async Task ApplyAsync_ExistingPrivateProfile_UpdatesBothManagedFilesWithEscapedReplacementKey()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "old-main-key");
        environment.WritePrivateProfile("https://old.example.test", "old-private-key");
        var key = "replacement-$-quote\"-slash\\-key";
        var request = new DesktopSetupRequest("https://provider.example", key, false, false);

        var result = await environment.CreateService().ApplyAsync(request, CancellationToken.None);

        Assert.True(result.Success);
        Assert.True(result.ProviderApplied);
        Assert.True(result.PrivateProfileApplied);
        Assert.False(result.PluginInstalled);
        var configLines = File.ReadAllLines(Path.Combine(environment.Paths.PrivateProfileHome, "config.toml"));
        Assert.Equal(3, configLines.Length);
        Assert.Equal("# Managed by Custom Provider Limits.", configLines[0]);
        Assert.Equal("[model_providers.codex-lb]", configLines[1]);
        Assert.Contains("https://provider.example", configLines[2]);
        var dotenv = File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, ".env"));
        Assert.Equal(2, File.ReadAllLines(Path.Combine(environment.Paths.PrivateProfileHome, ".env")).Length);
        Assert.Equal(key, new CodexEnvEditor().GetApiKey(dotenv));
        Assert.DoesNotContain(key, result.Message);
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task ApplyAsync_UsageRejected_PreservesSavedConnectionAndCredential()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "saved-key");
        environment.HttpHandler.StatusCode = HttpStatusCode.Unauthorized;
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var envPath = Path.Combine(environment.Paths.CodexHome, ".env");
        var beforeConfig = File.ReadAllBytes(configPath);
        var beforeEnvironment = File.ReadAllBytes(envPath);

        var result = await environment.CreateService().ApplyAsync(new DesktopSetupRequest("https://provider.example", "replacement-key", false, true), CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(result.ProviderApplied);
        Assert.False(result.PrivateProfileApplied);
        Assert.False(result.PluginInstalled);
        Assert.False(result.ConnectionVerified);
        Assert.Equal(beforeConfig, File.ReadAllBytes(configPath));
        Assert.Equal(beforeEnvironment, File.ReadAllBytes(envPath));
        Assert.Empty(environment.ProcessRunner.Calls);
        Assert.DoesNotContain("replacement-key", result.Message);
    }

    [Fact]
    public async Task ApplyAsync_WhenDesktopRuns_PreservesAllConfiguration()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "saved-key");
        environment.ProcessChecker.Running = true;
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var before = File.ReadAllBytes(configPath);
        var service = environment.CreateService();
        var request = new DesktopSetupRequest("https://provider.example", "replacement-key", false, true);

        var result = await service.ApplyAsync(request, CancellationToken.None);

        Assert.False(result.Success);
        Assert.True(result.RequiresDesktopClosed);
        Assert.Equal("Не удалось сохранить настройки. Закройте ChatGPT Desktop и повторите сохранение.", result.Message);
        Assert.False(result.ProviderApplied);
        Assert.False(result.PrivateProfileApplied);
        Assert.False(result.PluginInstalled);
        Assert.Equal(before, File.ReadAllBytes(configPath));
        Assert.False(Directory.Exists(environment.Paths.PrivateProfileHome));
        Assert.False(Directory.Exists(environment.Paths.WorkingDirectory));
        Assert.Empty(environment.HttpHandler.Requests);
        Assert.Empty(environment.ProcessRunner.Calls);
        Assert.DoesNotContain("replacement-key", result.Message);
    }

    [Fact]
    public async Task InstallPluginAsync_OnlyInstallsUiPluginAndItsPrivateProfile()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "main-key");
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var envPath = Path.Combine(environment.Paths.CodexHome, ".env");
        var beforeConfig = File.ReadAllBytes(configPath);
        var beforeEnvironment = File.ReadAllBytes(envPath);

        var result = await environment.CreateService().InstallPluginAsync(new DesktopSetupRequest("https://provider.example", "plugin-key", false, false), CancellationToken.None);

        Assert.True(result.Success);
        Assert.False(result.ProviderApplied);
        Assert.True(result.PrivateProfileApplied);
        Assert.True(result.PluginInstalled);
        Assert.True(result.ConnectionVerified);
        Assert.Equal(beforeConfig, File.ReadAllBytes(configPath));
        Assert.Equal(beforeEnvironment, File.ReadAllBytes(envPath));
        Assert.Equal("plugin-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, ".env"))));
        var calls = environment.ProcessRunner.Calls.ToArray();
        Assert.Contains(calls, call => call.Arguments.Take(3).SequenceEqual(["plugin", "marketplace", "add"]));
        Assert.Contains(calls, call => call.Arguments.Take(3).SequenceEqual(["plugin", "add", "custom-provider-limits@custom-provider-local"]));
        Assert.All(calls, call =>
        {
            Assert.DoesNotContain("plugin-key", string.Join(" ", call.Arguments));
            Assert.Equal(environment.Paths.CodexHome, call.Environment?["CODEX_HOME"]);
            Assert.Equal(environment.DesktopLocator.Installation?.CliPath, call.Executable);
        });
        var mcpPath = Assert.Single(Directory.GetFiles(environment.Paths.PackageRoot, "mcp.json", SearchOption.AllDirectories));
        var mcp = JsonNode.Parse(File.ReadAllText(mcpPath))!;
        var pluginRoot = Path.GetDirectoryName(mcpPath)!;
        Assert.Equal("OpencodeEtProxy.exe", (string?)mcp["mcpServers"]!["custom-provider-limits"]!["command"]);
        Assert.Equal("${PLUGIN_DATA}", (string?)mcp["mcpServers"]!["custom-provider-limits"]!["cwd"]);
        Assert.Equal(pluginRoot, (string?)mcp["mcpServers"]!["custom-provider-limits"]!["env"]!["CUSTOM_PROVIDER_LIMITS_PACKAGE_ROOT"]);
        Assert.Equal("mcp-server", (string?)mcp["mcpServers"]!["custom-provider-limits"]!["args"]![0]);
        Assert.Contains(Path.Combine(pluginRoot, "bin"), (string?)mcp["mcpServers"]!["custom-provider-limits"]!["env"]!["PATH"]);
        Assert.DoesNotContain("codex-lb-limits", string.Join(" ", calls.SelectMany(call => call.Arguments)));
    }

    [Fact]
    public async Task ApplyAsync_PluginCliFailure_ReportsCompletedProviderAndAllowsRetry()
    {
        using var environment = new SetupTestEnvironment();
        environment.ProcessRunner.Handler = (call, _) => Task.FromResult(call.Arguments.Take(2).SequenceEqual(["plugin", "add"])
            ? new ProcessResult(1, "", "Synthetic plugin-key failure")
            : new ProcessResult(0, "{}", ""));
        var service = environment.CreateService();
        var request = new DesktopSetupRequest("https://provider.example", "plugin-key", false, true);

        var failed = await service.ApplyAsync(request, CancellationToken.None);

        Assert.False(failed.Success);
        Assert.True(failed.ProviderApplied);
        Assert.True(failed.PrivateProfileApplied);
        Assert.False(failed.PluginInstalled);
        Assert.True(failed.ConnectionVerified);
        Assert.DoesNotContain("plugin-key", failed.Message);
        var savedKey = new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, ".env")));
        Assert.Equal("plugin-key", savedKey);
        environment.ProcessRunner.Handler = (_, _) => Task.FromResult(new ProcessResult(0, "{\"version\":\"0.3.0\"}", ""));

        var retried = await service.InstallPluginAsync(new DesktopSetupRequest("https://provider.example", "", true, false), CancellationToken.None);

        Assert.True(retried.Success);
        Assert.True(retried.PluginInstalled);
        Assert.False(retried.ProviderApplied);
    }

    [Fact]
    public async Task InstallPluginAsync_ForeignPrivateProfile_PreservesItsContent()
    {
        using var environment = new SetupTestEnvironment();
        Directory.CreateDirectory(environment.Paths.PrivateProfileHome);
        var configPath = Path.Combine(environment.Paths.PrivateProfileHome, "config.toml");
        var foreignConfig = Encoding.UTF8.GetBytes("# Foreign configuration\nkeep = true\n");
        File.WriteAllBytes(configPath, foreignConfig);

        var result = await environment.CreateService().InstallPluginAsync(new DesktopSetupRequest("https://provider.example", "plugin-key", false, false), CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(result.ProviderApplied);
        Assert.False(result.PrivateProfileApplied);
        Assert.False(result.PluginInstalled);
        Assert.Equal(foreignConfig, File.ReadAllBytes(configPath));
        Assert.False(File.Exists(Path.Combine(environment.Paths.PrivateProfileHome, ".env")));
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task ApplyAsync_ForeignMultiPluginMarketplace_PreservesBothProfilesBeforeCliMutation()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "main-saved-key");
        environment.WritePrivateProfile("https://old.example.test", "private-saved-key");
        environment.WriteMarketplaceRegistration(true, false);
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var envPath = Path.Combine(environment.Paths.CodexHome, ".env");
        var privateConfigPath = Path.Combine(environment.Paths.PrivateProfileHome, "config.toml");
        var privateEnvPath = Path.Combine(environment.Paths.PrivateProfileHome, ".env");
        var beforeConfig = File.ReadAllBytes(configPath);
        var beforeEnvironment = File.ReadAllBytes(envPath);
        var beforePrivateConfig = File.ReadAllBytes(privateConfigPath);
        var beforePrivateEnvironment = File.ReadAllBytes(privateEnvPath);

        var result = await environment.CreateService().ApplyAsync(new DesktopSetupRequest("https://provider.example", "replacement-key", false, true), CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(result.ProviderApplied);
        Assert.False(result.PrivateProfileApplied);
        Assert.False(result.PluginInstalled);
        Assert.Equal(beforeConfig, File.ReadAllBytes(configPath));
        Assert.Equal(beforeEnvironment, File.ReadAllBytes(envPath));
        Assert.Equal(beforePrivateConfig, File.ReadAllBytes(privateConfigPath));
        Assert.Equal(beforePrivateEnvironment, File.ReadAllBytes(privateEnvPath));
        Assert.Empty(environment.ProcessRunner.Calls);
        Assert.DoesNotContain("replacement-key", result.Message);
    }

    [Fact]
    public async Task ApplyAsync_SourceMigrationInstallFails_RestoresMarketplaceChoicesAndRetainsUpdatedProvider()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "old-key");
        environment.WritePrivateProfile("https://old.example.test", "old-key");
        var previousSource = environment.WriteMarketplaceRegistration(false, false);
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var expectedConfig = new CodexConfigEditor().Apply(File.ReadAllText(configPath), new Uri("https://provider.example/backend-api/codex"), configureModelCatalog: true);
        environment.ProcessRunner.Handler = (call, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var config = Toml.ToModel(File.ReadAllText(configPath));
            var marketplaces = (TomlTable)config["marketplaces"];
            var plugins = (TomlTable)config["plugins"];
            var exitCode = 0;
            if (call.Arguments.Take(3).SequenceEqual(["plugin", "marketplace", "remove"]))
            {
                marketplaces.Remove("custom-provider-local");
                plugins.Remove("custom-provider-limits@custom-provider-local");
            }
            else if (call.Arguments.Take(3).SequenceEqual(["plugin", "marketplace", "add"]))
            {
                marketplaces["custom-provider-local"] = new TomlTable
                {
                    ["source_type"] = "local",
                    ["source"] = call.Arguments[3]
                };
            }
            else if (call.Arguments.Take(2).SequenceEqual(["plugin", "add"]))
            {
                plugins["custom-provider-limits@custom-provider-local"] = new TomlTable { ["enabled"] = true };
                exitCode = 1;
            }

            File.WriteAllText(configPath, Toml.FromModel(config), new UTF8Encoding(false));
            return Task.FromResult(new ProcessResult(exitCode, "{}", "Synthetic replacement-key failure"));
        };

        var result = await environment.CreateService().ApplyAsync(new DesktopSetupRequest("https://provider.example", "replacement-key", false, true), CancellationToken.None);

        Assert.False(result.Success);
        Assert.True(result.ProviderApplied);
        Assert.True(result.PrivateProfileApplied);
        Assert.False(result.PluginInstalled);
        Assert.True(result.ConnectionVerified);
        Assert.Equal(expectedConfig, File.ReadAllText(configPath));
        var restored = Toml.ToModel(File.ReadAllText(configPath));
        Assert.Equal(previousSource, ((TomlTable)((TomlTable)restored["marketplaces"])["custom-provider-local"])["source"]);
        Assert.Equal(false, ((TomlTable)((TomlTable)restored["plugins"])["custom-provider-limits@custom-provider-local"])["enabled"]);
        Assert.Equal(false, ((TomlTable)((TomlTable)restored["plugins"])["unrelated@personal"])["enabled"]);
        Assert.Equal("replacement-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, ".env"))));
        Assert.Equal("replacement-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, ".env"))));
        var calls = environment.ProcessRunner.Calls.ToArray();
        Assert.Equal(3, calls.Length);
        Assert.Equal("remove", calls[0].Arguments[2]);
        Assert.Equal("add", calls[1].Arguments[2]);
        Assert.Equal("custom-provider-limits@custom-provider-local", calls[2].Arguments[2]);
        Assert.DoesNotContain("replacement-key", result.Message);
    }

    [Fact]
    public async Task ConcurrentMutations_SecondServiceDoesNotWriteProviderWhilePluginInstallHoldsLock()
    {
        using var environment = new SetupTestEnvironment();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        environment.ProcessRunner.Handler = async (_, cancellationToken) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return new ProcessResult(0, "{\"version\":\"0.3.0\"}", "");
        };
        var firstService = environment.CreateService();
        var secondService = environment.CreateService();
        var request = new DesktopSetupRequest("https://provider.example", "plugin-key", false, true);
        var firstOperation = firstService.InstallPluginAsync(request, CancellationToken.None);
        DesktopSetupResult? blocked = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            blocked = await secondService.ApplyAsync(request, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            release.TrySetResult();
            await firstOperation.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.NotNull(blocked);
        Assert.False(blocked.Success);
        Assert.False(blocked.ProviderApplied);
        Assert.False(File.Exists(Path.Combine(environment.Paths.CodexHome, "config.toml")));
        Assert.True((await firstOperation).PluginInstalled);
    }

    [Fact]
    public async Task ApplyAsync_PendingPrivateProfileRecovery_RestoresThenAppliesConsistentNewFiles()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "old-key");
        environment.WritePrivateProfile("https://old.example.test", "old-key");
        var configPath = Path.Combine(environment.Paths.PrivateProfileHome, "config.toml");
        var envPath = Path.Combine(environment.Paths.PrivateProfileHome, ".env");
        var originalConfig = File.ReadAllBytes(configPath);
        var originalEnvironment = File.ReadAllBytes(envPath);
        environment.WritePrivateProfile("https://interrupted.example.test", "partial-key");
        var recoveryDirectory = Path.Combine(environment.Paths.WorkingDirectory, "recovery");
        Directory.CreateDirectory(recoveryDirectory);
        var recoveryPath = Path.Combine(recoveryDirectory, "private-profile.json");
        File.WriteAllText(recoveryPath, JsonSerializer.Serialize(new { ProfileHome = environment.Paths.PrivateProfileHome, OriginalConfig = originalConfig, OriginalEnv = originalEnvironment }), new UTF8Encoding(false));
        var service = environment.CreateService();

        var pendingState = await service.DetectAsync(CancellationToken.None);

        Assert.True(File.Exists(recoveryPath));
        Assert.NotEmpty(pendingState.StatusMessage);

        var result = await service.ApplyAsync(new DesktopSetupRequest("https://provider.example", "replacement-key", false, false), CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.True(result.ProviderApplied);
        Assert.True(result.PrivateProfileApplied);
        Assert.False(result.PluginInstalled);
        Assert.False(File.Exists(recoveryPath));
        Assert.Equal("replacement-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(envPath)));
        var config = Toml.ToModel(File.ReadAllText(configPath));
        Assert.Equal("https://provider.example", ((TomlTable)((TomlTable)config["model_providers"])["codex-lb"])["base_url"]);
        Assert.Equal(new[] { ".env", "config.toml" }, Directory.GetFiles(environment.Paths.PrivateProfileHome).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task ApplyAsync_ConnectionOnlyRecoversPendingPluginBeforeWritingProviderAndLaterPluginRetryKeepsIt()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "old-key");
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var originalConfig = File.ReadAllBytes(configPath);
        var recoveryDirectory = Path.Combine(environment.Paths.WorkingDirectory, "recovery");
        Directory.CreateDirectory(recoveryDirectory);
        var recoveryPath = Path.Combine(recoveryDirectory, "plugin-install.json");
        var recovery = new
        {
            CodexHome = environment.Paths.CodexHome,
            OriginalConfig = originalConfig,
            Destination = Path.Combine(environment.Paths.PackageRoot, "0.3.0"),
            Backup = Path.Combine(environment.Paths.PackageRoot, ".previous-interrupted"),
            HadPrevious = false
        };
        File.WriteAllText(recoveryPath, JsonSerializer.Serialize(recovery), new UTF8Encoding(false));
        var service = environment.CreateService();

        var applied = await service.ApplyAsync(new DesktopSetupRequest("https://provider.example", "replacement-key", false, false), CancellationToken.None);

        Assert.True(applied.Success, applied.Message);
        Assert.True(applied.ProviderApplied);
        Assert.False(applied.PluginInstalled);
        Assert.False(File.Exists(recoveryPath));
        Assert.Empty(environment.ProcessRunner.Calls);
        var appliedConfig = File.ReadAllBytes(configPath);

        var installed = await service.InstallPluginAsync(new DesktopSetupRequest("https://provider.example", "", true, false), CancellationToken.None);

        Assert.True(installed.Success, installed.Message);
        Assert.True(installed.PluginInstalled);
        Assert.False(installed.ProviderApplied);
        Assert.Equal(appliedConfig, File.ReadAllBytes(configPath));
        var config = Toml.ToModel(File.ReadAllText(configPath));
        Assert.Equal("https://provider.example/backend-api/codex", ((TomlTable)((TomlTable)config["model_providers"])["codex-lb"])["base_url"]);
        Assert.Equal("replacement-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, ".env"))));
    }

    [Fact]
    public void RequestToString_ExcludesCredentialAndServerAddress()
    {
        var request = new DesktopSetupRequest("https://private.example.test", "sensitive-key", false, true);

        var text = request.ToString();

        Assert.DoesNotContain(request.ApiKey, text);
        Assert.DoesNotContain(request.BaseUrl, text);
    }

    [Fact]
    public async Task DetectAsync_MissingDesktop_LeavesConfigurationAvailableForInspection()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "saved-key");
        environment.DesktopLocator.Installation = null;

        var state = await environment.CreateService().DetectAsync(CancellationToken.None);

        Assert.Null(state.Desktop);
        Assert.True(state.Provider.IsConfigured);
        Assert.True(state.Provider.HasSavedKey);
        Assert.Empty(environment.ProcessRunner.Calls);
    }
}
