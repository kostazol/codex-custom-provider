using System.Text.Json;
using Tomlyn;
using Tomlyn.Model;

namespace LunaDesktopSetup.Core.Tests;

public sealed class ProviderSelectionTests
{
    [Fact]
    public async Task DisableAndEnable_PreserveSavedProviderCredentialsComponentsAndAuthentication()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://provider.example.test", "synthetic-main-key");
        environment.WritePrivateProfile("https://other.example.test", "synthetic-private-key");
        environment.WriteMarketplaceRegistration(true, true);
        var auth = Path.Combine(environment.Paths.CodexHome, "auth.json");
        File.WriteAllText(auth, "retained synthetic sign-in");
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var before = Toml.ToModel(File.ReadAllText(configPath));
        var definition = Toml.FromModel((TomlTable)before["model_providers"]);
        var plugins = Toml.FromModel((TomlTable)before["plugins"]);
        var retained = Directory.GetFiles(environment.Paths.CodexHome).Where(path => path != configPath).Concat(Directory.GetFiles(environment.Paths.PrivateProfileHome)).ToDictionary(path => path, File.ReadAllBytes);
        var service = environment.CreateService();
        Assert.True((await service.InstallTrayAsync(true, CancellationToken.None)).Success);
        var startup = environment.TrayStartup.Command;
        await using var tray = ProviderLimitsTraySession.TryStart(environment.Paths, _ => throw new InvalidOperationException("Provider selection must retain the tray."));
        Assert.NotNull(tray);

        Assert.True((await service.UseOpenAiAsync(CancellationToken.None)).Success);
        var disabled = Toml.ToModel(File.ReadAllText(configPath));
        Assert.False(disabled.ContainsKey("model_provider"));
        Assert.False(disabled.ContainsKey("model"));
        Assert.False(disabled.ContainsKey("model_reasoning_effort"));
        Assert.Equal(definition, Toml.FromModel((TomlTable)disabled["model_providers"]));
        Assert.True((await service.DetectAsync(CancellationToken.None)).Tray.IsRunning);

        Assert.True((await service.EnableProviderAsync(CancellationToken.None)).Success);
        Assert.True((await service.EnableProviderAsync(CancellationToken.None)).Success);
        var enabled = Toml.ToModel(File.ReadAllText(configPath));
        Assert.Equal("codex-lb", enabled["model_provider"]);
        Assert.Equal(definition, Toml.FromModel((TomlTable)enabled["model_providers"]));
        Assert.Equal(plugins, Toml.FromModel((TomlTable)enabled["plugins"]));
        Assert.All(retained, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
        Assert.Equal(startup, environment.TrayStartup.Command);
        Assert.True((await service.DetectAsync(CancellationToken.None)).Tray.IsRunning);
        Assert.Empty(environment.HttpHandler.Requests);
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task EnableProvider_RefusesOpenDesktopAndRecoversItsOwnPendingSelection()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://provider.example.test", "synthetic-key");
        var service = environment.CreateService();
        Assert.True((await service.UseOpenAiAsync(CancellationToken.None)).Success);
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var disabled = File.ReadAllBytes(configPath);
        environment.ProcessChecker.Running = true;
        var blocked = await service.EnableProviderAsync(CancellationToken.None);
        Assert.False(blocked.Success);
        Assert.Contains("Закройте ChatGPT Desktop", blocked.Message);
        Assert.Equal(disabled, File.ReadAllBytes(configPath));
        environment.ProcessChecker.Running = false;
        var intent = Path.Combine(environment.Paths.WorkingDirectory, "recovery", "reset-intent.json");
        Directory.CreateDirectory(Path.GetDirectoryName(intent)!);
        File.WriteAllText(intent, JsonSerializer.Serialize(new { Version = 2, Paths = environment.Paths, Action = 5, SyncProviderKey = false, KeyCommitted = false }));
        Assert.True((await service.EnableProviderAsync(CancellationToken.None)).Success);
        Assert.False(File.Exists(intent));
        Assert.Equal("codex-lb", Toml.ToModel(File.ReadAllText(configPath))["model_provider"]);
    }

    [Fact]
    public async Task EnableProvider_MissingKeyDoesNotLeaveAnUnrecoverableIntent()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://provider.example.test", "synthetic-key");
        File.Delete(Path.Combine(environment.Paths.CodexHome, ".env"));
        var service = environment.CreateService();
        var failed = await service.EnableProviderAsync(CancellationToken.None);
        Assert.False(failed.Success);
        Assert.False(File.Exists(Path.Combine(environment.Paths.WorkingDirectory, "recovery", "reset-intent.json")));
        Assert.True((await service.SaveKeyAsync(new DesktopSetupRequest("https://provider.example.test", "synthetic-new-key", false, false), CancellationToken.None)).Success);
        Assert.True((await service.EnableProviderAsync(CancellationToken.None)).Success);
    }

    [Fact]
    public async Task SaveAddress_CanKeepAnInstalledProviderDisabled()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://previous.example.test", "synthetic-key");
        var service = environment.CreateService();
        Assert.True((await service.UseOpenAiAsync(CancellationToken.None)).Success);
        var saved = await service.ApplyAsync(new DesktopSetupRequest("https://updated.example.test", "", true, false) { ActivateProvider = false }, CancellationToken.None);
        Assert.True(saved.Success, saved.Message);
        var state = await service.DetectAsync(CancellationToken.None);
        Assert.True(state.Provider.IsConfigured);
        Assert.False(state.Provider.IsActive);
        Assert.True(state.IsNativeProviderActive);
        Assert.Equal("https://updated.example.test", state.Provider.BaseUrl);
        Assert.True((await service.EnableProviderAsync(CancellationToken.None)).Success);
        Assert.True((await service.DetectAsync(CancellationToken.None)).Provider.IsActive);
    }

    [Fact]
    public async Task Detection_DistinguishesFreshDesktopFromTrayOnlySetup()
    {
        using var environment = new SetupTestEnvironment();
        var service = environment.CreateService();
        Assert.NotNull((await service.DetectAsync(CancellationToken.None)).Desktop);
        Assert.False((await service.DetectAsync(CancellationToken.None)).HasCustomSetup);
        await new ProviderLimitsTrayInstallation(environment.Paths, environment.TrayStartup).InstallAsync(environment.ApplicationExecutable, new Version(1, 6, 12), false, CancellationToken.None);
        Assert.True((await service.DetectAsync(CancellationToken.None)).HasCustomSetup);
        Assert.True((await service.RemoveTrayAsync(CancellationToken.None)).Success);
        Assert.False((await service.DetectAsync(CancellationToken.None)).HasCustomSetup);
    }
}
