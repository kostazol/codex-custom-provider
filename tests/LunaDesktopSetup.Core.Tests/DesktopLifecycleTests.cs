using System.Text.Json;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.Processes;
using Tomlyn;
using Tomlyn.Model;

namespace LunaDesktopSetup.Core.Tests;

public sealed class DesktopLifecycleTests
{
    [Fact]
    public async Task SaveKeyAsync_KeyOnlySetupDoesNotInstallProviderOrPlugin()
    {
        using var environment = new SetupTestEnvironment();
        var service = environment.CreateService();

        var saved = await service.SaveKeyAsync(new DesktopSetupRequest("https://key.example.test", "key-only-value", false, true), CancellationToken.None);

        Assert.True(saved.Success, saved.Message);
        Assert.False(saved.ProviderApplied);
        Assert.True(saved.PrivateProfileApplied);
        Assert.False(saved.PluginInstalled);
        Assert.False(Directory.Exists(environment.Paths.CodexHome));
        var state = await service.DetectAsync(CancellationToken.None);
        Assert.True(state.HasSavedKey);
        Assert.False(state.Provider.IsConfigured);
        Assert.False(state.HasLimitsPlugin);
        Assert.True(state.IsNativeProviderActive);
        Assert.True((await service.VerifyAsync(new DesktopSetupRequest("https://key.example.test", "", true, false), CancellationToken.None)).Success);
        Assert.All(environment.HttpHandler.Keys, key => Assert.Equal("key-only-value", key));
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task SaveKeyAsync_SameEndpointUpdatesMainKeyWithoutChangingProviderConfiguration()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://saved.example.test", "old-main-key");
        environment.WritePrivateProfile("https://saved.example.test", "old-private-key");
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var originalConfig = File.ReadAllBytes(configPath);

        var saved = await environment.CreateService().SaveKeyAsync(new DesktopSetupRequest("https://saved.example.test", "replacement-key", false, false), CancellationToken.None);

        Assert.True(saved.Success, saved.Message);
        Assert.Equal(originalConfig, File.ReadAllBytes(configPath));
        Assert.Equal("replacement-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, ".env"))));
        Assert.Equal("replacement-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, ".env"))));
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task SaveKeyAsync_DifferentServerRetainsActiveCredentialAndResolvesMatchingSavedKey()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://active.example.test", "active-key");
        var service = environment.CreateService();
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var originalConfig = File.ReadAllBytes(configPath);

        var saved = await service.SaveKeyAsync(new DesktopSetupRequest("https://separate.example.test", "separate-key", false, false), CancellationToken.None);

        Assert.True(saved.Success, saved.Message);
        Assert.Equal(originalConfig, File.ReadAllBytes(configPath));
        Assert.Equal("active-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, ".env"))));
        Assert.True((await service.VerifyAsync(new DesktopSetupRequest("https://separate.example.test", "", true, false), CancellationToken.None)).Success);
        Assert.True((await service.VerifyAsync(new DesktopSetupRequest("https://active.example.test", "", true, false), CancellationToken.None)).Success);
        Assert.Equal(new[] { "separate-key", "separate-key", "separate-key", "active-key", "active-key" }, environment.HttpHandler.Keys);
    }

    [Fact]
    public async Task UseOpenAiAsync_PreservesCustomProviderKeysPluginAndSignIn()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://saved.example.test", "main-key");
        environment.WritePrivateProfile("https://saved.example.test", "private-key");
        environment.WriteMarketplaceRegistration(false, true);
        var authPath = Path.Combine(environment.Paths.CodexHome, "auth.json");
        File.WriteAllText(authPath, "synthetic-sign-in");
        var envPath = Path.Combine(environment.Paths.CodexHome, ".env");
        var privatePath = Path.Combine(environment.Paths.PrivateProfileHome, ".env");
        var originalEnv = File.ReadAllBytes(envPath);
        var originalPrivate = File.ReadAllBytes(privatePath);
        var service = environment.CreateService();

        var selected = await service.UseOpenAiAsync(CancellationToken.None);

        Assert.True(selected.Success, selected.Message);
        var state = await service.DetectAsync(CancellationToken.None);
        Assert.True(state.Provider.IsConfigured);
        Assert.False(state.Provider.IsActive);
        Assert.True(state.IsNativeProviderActive);
        Assert.True(state.HasLimitsPlugin);
        Assert.True(state.HasSavedKey);
        Assert.Equal(originalEnv, File.ReadAllBytes(envPath));
        Assert.Equal(originalPrivate, File.ReadAllBytes(privatePath));
        Assert.Equal("synthetic-sign-in", File.ReadAllText(authPath));
        var config = Toml.ToModel(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, "config.toml")));
        Assert.False(config.ContainsKey("model"));
        Assert.False(config.ContainsKey("model_reasoning_effort"));
        Assert.True(((TomlTable)config["model_providers"]).ContainsKey("codex-lb"));
        Assert.Empty(environment.ProcessRunner.Calls);
        Assert.Empty(environment.HttpHandler.Requests);
    }

    [Fact]
    public async Task RemovePluginAsync_RegistrationWithoutCacheIsDetectedAndKeysProviderAndSignInRemain()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://saved.example.test", "main-key");
        environment.WritePrivateProfile("https://saved.example.test", "private-key");
        environment.WriteMarketplaceRegistration(false, true);
        var authPath = Path.Combine(environment.Paths.CodexHome, "auth.json");
        File.WriteAllText(authPath, "synthetic-sign-in");
        var service = environment.CreateService();
        var before = await service.DetectAsync(CancellationToken.None);
        Assert.False(before.Plugin.IsInstalled);
        Assert.True(before.HasLimitsPlugin);
        environment.ProcessRunner.Handler = (call, _) => Task.FromResult(RemoveRegistration(environment, call));

        var removed = await service.RemovePluginAsync(CancellationToken.None);

        Assert.True(removed.Success, removed.Message);
        var after = await service.DetectAsync(CancellationToken.None);
        Assert.True(after.Provider.IsConfigured);
        Assert.True(after.Provider.IsActive);
        Assert.True(after.HasSavedKey);
        Assert.False(after.HasLimitsPlugin);
        Assert.True(Directory.Exists(environment.Paths.PrivateProfileHome));
        Assert.Equal("main-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, ".env"))));
        Assert.Equal("private-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, ".env"))));
        Assert.Equal("synthetic-sign-in", File.ReadAllText(authPath));
        Assert.DoesNotContain(environment.ProcessRunner.Calls, call => call.Arguments.Contains("logout"));
        Assert.Empty(environment.HttpHandler.Requests);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task KeyAndProviderActions_RunningDesktopRefusesBeforeAnyWrite(int action)
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://saved.example.test", "saved-key");
        environment.ProcessChecker.Running = true;
        var files = Directory.GetFiles(environment.Root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        var service = environment.CreateService();

        var result = action == 0
            ? await service.SaveKeyAsync(new DesktopSetupRequest("https://saved.example.test", "new-key", false, false), CancellationToken.None)
            : await service.UseOpenAiAsync(CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("Закройте ChatGPT Desktop", result.Message);
        Assert.Equal(files.Keys.Order(), Directory.GetFiles(environment.Root, "*", SearchOption.AllDirectories).Order());
        Assert.All(files, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
        Assert.Empty(environment.HttpHandler.Requests);
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task RemovePluginAsync_PartialMarketplaceFailureKeepsIndependentRetryAvailable()
    {
        using var environment = new SetupTestEnvironment();
        environment.WritePrivateProfile("https://saved.example.test", "private-key");
        Directory.CreateDirectory(environment.Paths.CodexHome);
        environment.WriteMarketplaceRegistration(false, true);
        var authPath = Path.Combine(environment.Paths.CodexHome, "auth.json");
        File.WriteAllText(authPath, "synthetic-sign-in");
        var failMarketplace = true;
        environment.ProcessRunner.Handler = (call, _) => Task.FromResult(failMarketplace && call.Arguments.Take(3).SequenceEqual(["plugin", "marketplace", "remove"]) ? new ProcessResult(1, "", "synthetic-error") : RemoveRegistration(environment, call));
        var service = environment.CreateService();

        var failed = await service.RemovePluginAsync(CancellationToken.None);

        Assert.False(failed.Success);
        Assert.True((await service.DetectAsync(CancellationToken.None)).HasLimitsPlugin);
        failMarketplace = false;
        var repeated = await service.RemovePluginAsync(CancellationToken.None);
        Assert.True(repeated.Success, repeated.Message);
        var state = await service.DetectAsync(CancellationToken.None);
        Assert.False(state.HasLimitsPlugin);
        Assert.True(state.HasSavedKey);
        Assert.True(File.Exists(authPath));
        Assert.DoesNotContain(environment.ProcessRunner.Calls, call => call.Arguments.Contains("logout"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingKeySave_OnlyCommittedPrivateKeyMaySynchronizeMainCredential(bool keyCommitted)
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://saved.example.test", "main-key");
        environment.WritePrivateProfile("https://saved.example.test", keyCommitted ? "new-private-key" : "old-private-key");
        WriteIntent(environment, 4, true, keyCommitted);

        var result = await environment.CreateService().UseOpenAiAsync(CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Equal(keyCommitted ? "new-private-key" : "main-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, ".env"))));
        Assert.Empty(environment.HttpHandler.Requests);
    }

    [Fact]
    public async Task PendingNativeSelection_RemainsRetryableAfterRootSelectionWasAlreadyWritten()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://saved.example.test", "main-key");
        new CodexConfigurator(null, null, environment.ProcessChecker).UseOpenAi(environment.Paths.CodexHome);
        WriteIntent(environment, 3, false, false);
        var service = environment.CreateService();

        var pending = await service.DetectAsync(CancellationToken.None);

        Assert.True(pending.IsNativeProviderActive);
        Assert.True(pending.HasPendingNativeSelection);
        var completed = await service.UseOpenAiAsync(CancellationToken.None);
        Assert.True(completed.Success, completed.Message);
        Assert.False((await service.DetectAsync(CancellationToken.None)).HasPendingNativeSelection);
        Assert.Equal("main-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, ".env"))));
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task ResetAsync_FailedLogoutIntentRetriesBeforeNewSaveAndLegacyIntentRetainsSignIn()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://saved.example.test", "old-key");
        var authPath = Path.Combine(environment.Paths.CodexHome, "auth.json");
        File.WriteAllText(authPath, "synthetic-sign-in");
        var journalPath = Path.Combine(environment.Paths.WorkingDirectory, "recovery", "reset-intent.json");
        Directory.CreateDirectory(Path.GetDirectoryName(journalPath)!);
        File.WriteAllText(journalPath, JsonSerializer.Serialize(new { Version = 1, Paths = environment.Paths }));
        var service = environment.CreateService();
        Assert.True((await service.UseOpenAiAsync(CancellationToken.None)).Success);
        Assert.True(File.Exists(authPath));
        Assert.Empty(environment.ProcessRunner.Calls);
        environment.ProcessRunner.Handler = (_, _) => Task.FromResult(new ProcessResult(1, "private-output", "private-error"));

        var failed = await service.ResetAsync(CancellationToken.None);

        Assert.False(failed.Success);
        Assert.DoesNotContain("private-output", failed.Message);
        Assert.DoesNotContain("private-error", failed.Message);
        Assert.True(File.Exists(journalPath));
        environment.ProcessRunner.Handler = (call, _) => Task.FromResult(RemoveRegistration(environment, call));
        var saved = await service.SaveKeyAsync(new DesktopSetupRequest("https://replacement.example.test", "new-key", false, false), CancellationToken.None);
        Assert.True(saved.Success, saved.Message);
        Assert.False(File.Exists(authPath));
        Assert.False(File.Exists(journalPath));
        Assert.Equal("new-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, ".env"))));
        Assert.Single(environment.HttpHandler.Requests);
        Assert.All(environment.ProcessRunner.Calls, call =>
        {
            Assert.Equal(new[] { "logout" }, call.Arguments);
            foreach (var key in new[] { "CODEX_API_KEY", "OPENAI_API_KEY", "CODEX_ACCESS_TOKEN", "CODEXLB_API_KEY" })
            {
                Assert.Equal("", call.Environment![key]);
            }
        });
    }

    private static void WriteIntent(SetupTestEnvironment environment, int action, bool syncProviderKey, bool keyCommitted)
    {
        var path = Path.Combine(environment.Paths.WorkingDirectory, "recovery", "reset-intent.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(new { Version = 2, Paths = environment.Paths, Action = action, SyncProviderKey = syncProviderKey, KeyCommitted = keyCommitted }));
    }

    private static ProcessResult RemoveRegistration(SetupTestEnvironment environment, ProcessInvocation call)
    {
        if (call.Arguments.SequenceEqual(["logout"]))
        {
            var auth = Path.Combine(environment.Paths.CodexHome, "auth.json");
            if (File.Exists(auth))
            {
                File.Delete(auth);
            }

            return new ProcessResult(0, "", "");
        }

        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var config = Toml.ToModel(File.ReadAllText(configPath));
        if (call.Arguments.Take(2).SequenceEqual(["plugin", "remove"]) && config.TryGetValue("plugins", out var value) && value is TomlTable plugins)
        {
            plugins.Remove(call.Arguments[2]);
        }
        else if (call.Arguments.Take(3).SequenceEqual(["plugin", "marketplace", "remove"]) && config.TryGetValue("marketplaces", out value) && value is TomlTable marketplaces)
        {
            marketplaces.Remove(call.Arguments[3]);
        }

        File.WriteAllText(configPath, Toml.FromModel(config));
        return new ProcessResult(0, "{}", "");
    }
}
