using Tomlyn;
using Tomlyn.Model;

namespace LunaDesktopSetup.Core.Tests;

public sealed class ModelCatalogUpgradeTests
{
    [Theory]
    [InlineData("http://127.0.0.1:2455", false)]
    [InlineData("https://provider.example.test/team", false)]
    [InlineData("https://provider.example.test", true)]
    public async Task Upgrade_OldSettingsOnlyChangeTheModelCatalog(string endpoint, bool localOverride)
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider(endpoint, "saved-key");
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var sessionPath = Path.Combine(environment.Paths.CodexHome, "history.jsonl");
        File.WriteAllText(sessionPath, "synthetic history");
        var oldConfig = string.Join("\r\n", File.ReadAllLines(configPath).Where(line => !line.StartsWith("model_catalog_url", StringComparison.Ordinal))) + "\r\n";
        if (localOverride)
        {
            oldConfig = "model_catalog_json = 'old-models.json'\r\n" + oldConfig;
        }

        File.WriteAllText(configPath, oldConfig);
        var keyPath = Path.Combine(environment.Paths.CodexHome, ".env");
        var before = File.ReadAllBytes(keyPath);
        var service = environment.CreateService();
        var detected = await service.DetectAsync(CancellationToken.None);
        Assert.True(detected.Provider.NeedsCatalogUpgrade);
        Assert.Equal(localOverride, detected.Provider.HasLocalCatalogOverride);

        environment.ProcessChecker.Running = true;
        var blocked = await service.UpdateModelCatalogAsync(localOverride, CancellationToken.None);
        Assert.True(blocked.RequiresDesktopClosed);
        Assert.Equal(oldConfig, File.ReadAllText(configPath));
        Assert.Empty(environment.HttpHandler.Requests);
        environment.ProcessChecker.Running = false;

        if (localOverride)
        {
            var skipped = await service.UpdateModelCatalogAsync(false, CancellationToken.None);
            Assert.False(skipped.Success);
            Assert.Equal(oldConfig, File.ReadAllText(configPath));
        }

        var result = await service.UpdateModelCatalogAsync(localOverride, CancellationToken.None);

        Assert.True(result.Success, result.Message);
        var config = File.ReadAllText(configPath);
        var values = Toml.ToModel(config);
        var provider = (TomlTable)((TomlTable)values["model_providers"])["codex-lb"];
        Assert.Equal(endpoint + "/backend-api/codex/models", provider["model_catalog_url"]);
        Assert.Equal("custom-model", values["model"]);
        Assert.Equal("high", values["model_reasoning_effort"]);
        Assert.Equal(true, ((TomlTable)values["features"])["api_key_model_discovery"]);
        Assert.Equal("codex-lb", values["model_provider"]);
        Assert.Equal(true, values["unrelated"]);
        if (localOverride)
        {
            Assert.DoesNotContain("model_catalog_json", values.Keys);
            Assert.StartsWith("# model_catalog_json = 'old-models.json'\r\n", config);
        }

        Assert.False((await service.DetectAsync(CancellationToken.None)).Provider.NeedsCatalogUpgrade);
        Assert.Equal(before, File.ReadAllBytes(keyPath));
        Assert.Equal("synthetic history", File.ReadAllText(sessionPath));
        Assert.Empty(environment.ProcessRunner.Calls);
        Assert.Equal(endpoint + "/backend-api/codex/models", Assert.Single(environment.HttpHandler.Requests).AbsoluteUri);
        Assert.Equal("saved-key", Assert.Single(environment.HttpHandler.Keys));
        Assert.False(Directory.Exists(environment.Paths.PrivateProfileHome));
        Assert.True((await service.UpdateModelCatalogAsync(false, CancellationToken.None)).Success);
        Assert.Equal(config, File.ReadAllText(configPath));
    }

    [Theory]
    [InlineData("http://127.0.0.1:2455")]
    [InlineData("https://provider.example.test/team")]
    public async Task Install_CurrentSetupAlreadyHasACatalog(string endpoint)
    {
        using var environment = new SetupTestEnvironment();
        var service = environment.CreateService();

        Assert.False((await service.DetectAsync(CancellationToken.None)).Provider.NeedsCatalogUpgrade);
        var installed = await service.ApplyAsync(new DesktopSetupRequest(endpoint, "synthetic-key", false, false), CancellationToken.None);

        Assert.True(installed.Success, installed.Message);
        var provider = (await service.DetectAsync(CancellationToken.None)).Provider;
        Assert.True(provider.IsConfigured);
        Assert.False(provider.NeedsCatalogUpgrade);
        var config = File.ReadAllText(Path.Combine(environment.Paths.CodexHome, "config.toml"));
        Assert.Contains("model_catalog_url = \"" + endpoint + "/backend-api/codex/models\"", config);
    }

    [Fact]
    public async Task Detect_ExplicitCatalogDoesNotRequireMigration()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://provider.example.test", "synthetic-key");
        var path = Path.Combine(environment.Paths.CodexHome, "config.toml");
        File.AppendAllText(path, "model_catalog_url = 'https://provider.example.test/custom-catalog'\r\n");
        var original = File.ReadAllText(path);
        var service = environment.CreateService();

        Assert.False((await service.DetectAsync(CancellationToken.None)).Provider.NeedsCatalogUpgrade);
        Assert.True((await service.UpdateModelCatalogAsync(false, CancellationToken.None)).Success);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("[features]\r\napi_key_model_discovery = false\r\nother_feature = true\r\n")]
    [InlineData("features = { api_key_model_discovery = false, other_feature = true }\r\n")]
    public async Task Repair_ExistingRemoteCatalogEnablesDiscoveryAndPreservesOtherFeatures(string features)
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://provider.example.test", "saved-key");
        var path = Path.Combine(environment.Paths.CodexHome, "config.toml");
        File.AppendAllText(path, "model_catalog_url = 'https://provider.example.test/backend-api/codex/models'\r\n");
        var original = File.ReadAllText(path);
        File.WriteAllText(path, features.StartsWith("[", StringComparison.Ordinal) ? original + features : features + original);
        var service = environment.CreateService();

        Assert.True((await service.DetectAsync(CancellationToken.None)).Provider.NeedsCatalogUpgrade);

        var result = await service.UpdateModelCatalogAsync(false, CancellationToken.None);

        Assert.True(result.Success, result.Message);
        var config = Toml.ToModel(File.ReadAllText(path));
        var settings = (TomlTable)config["features"];
        Assert.Equal(true, settings["api_key_model_discovery"]);
        Assert.Equal(true, settings["other_feature"]);
        Assert.Equal("custom-model", config["model"]);
        Assert.False((await service.DetectAsync(CancellationToken.None)).Provider.NeedsCatalogUpgrade);
    }

    [Fact]
    public async Task Repair_EmptyRemoteCatalogRestoresTheBundledList()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://provider.example.test", "saved-key");
        var path = Path.Combine(environment.Paths.CodexHome, "config.toml");
        File.AppendAllText(path, "model_catalog_url = 'https://provider.example.test/backend-api/codex/models'\r\n");
        environment.HttpHandler.CatalogResponse = """{"models":[]}""";
        var service = environment.CreateService(captureDiagnostics: true);

        var result = await service.UpdateModelCatalogAsync(false, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("Встроенный список восстановлен", result.Message);
        Assert.Contains("InvalidDataException", result.DiagnosticReport);
        var config = Toml.ToModel(File.ReadAllText(path));
        var provider = (TomlTable)((TomlTable)config["model_providers"])["codex-lb"];
        Assert.False(provider.ContainsKey("model_catalog_url"));
        Assert.Equal("codex-lb", config["model_provider"]);
        Assert.Equal("custom-model", config["model"]);
    }

    [Fact]
    public async Task Install_EmptyRemoteCatalogKeepsTheBundledList()
    {
        using var environment = new SetupTestEnvironment();
        environment.HttpHandler.CatalogResponse = """{"models":[]}""";
        const string endpoint = "http://127.0.0.1:2455";
        var service = environment.CreateService();

        var installed = await service.ApplyAsync(new DesktopSetupRequest(endpoint, "synthetic-key", false, false), CancellationToken.None);

        Assert.True(installed.Success, installed.Message);
        var config = Toml.ToModel(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, "config.toml")));
        var provider = (TomlTable)((TomlTable)config["model_providers"])["codex-lb"];
        Assert.False(provider.ContainsKey("model_catalog_url"));
        Assert.False(config.ContainsKey("features"));
    }
}
