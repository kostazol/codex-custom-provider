using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.Processes;
using Tomlyn;
using Tomlyn.Model;

namespace LunaDesktopSetup.Core.Tests;

public sealed class DesktopResetTests
{
    [Fact]
    public async Task ResetAsync_RemovesOwnedSettingsAndBothPluginsAndForcesNativeDefaults()
    {
        using var environment = new SetupTestEnvironment();
        Directory.CreateDirectory(environment.Paths.CodexHome);
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var envPath = Path.Combine(environment.Paths.CodexHome, ".env");
        File.WriteAllText(configPath, "model_provider = \"previous-custom\"\r\nmodel = \"previous-model\"\r\nmodel_reasoning_effort = \"high\"\r\nmodel_verbosity = \"low\"\r\nunrelated = true\r\n[model_providers.previous-custom]\r\nbase_url = \"https://previous.example.test\"\r\n");
        File.WriteAllText(envPath, "OTHER_KEY=\"keep\"\r\nCODEXLB_API_KEY=\"previous-key\"\r\n");
        new CodexConfigurator(null, null, environment.ProcessChecker).Configure(environment.Paths.CodexHome, new Uri("https://provider.example/backend-api/codex"), "current-key", null, null, true);
        var unrelatedRecoveryFile = Path.Combine(environment.Paths.CodexHome, ".OpencodeEtProxy-codex", "my-notes.txt");
        File.WriteAllText(unrelatedRecoveryFile, "preserved notes");
        environment.WritePrivateProfile("https://provider.example", "private-key");
        var previousSource = environment.WriteMarketplaceRegistration(false, true);
        var legacyDirectory = WriteLegacyPlugin(environment);
        var ownedPackage = Path.Combine(environment.Paths.PackageRoot, "0.2.0");
        Directory.CreateDirectory(ownedPackage);
        File.WriteAllText(Path.Combine(ownedPackage, ".luna-desktop-setup-package.json"), "{\"application\":\"LunaDesktopSetup\",\"version\":\"0.2.0\"}");
        var otherPackage = Path.Combine(environment.Paths.PackageRoot, "unrelated");
        Directory.CreateDirectory(otherPackage);
        File.WriteAllText(Path.Combine(otherPackage, "keep.txt"), "keep");
        var authPath = Path.Combine(environment.Paths.CodexHome, "auth.json");
        File.WriteAllText(authPath, "synthetic-sign-in");
        var preserved = new[] { "history.jsonl", "sessions/chat.json", "workspaces/project.json" };
        foreach (var relative in preserved)
        {
            var path = Path.Combine(environment.Paths.CodexHome, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "synthetic-preserved-data");
        }

        environment.ProcessRunner.Handler = (call, _) => Task.FromResult(RemoveRegistration(environment, call));

        var result = await environment.CreateService().ResetAsync(CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Полная очистка завершена. Включён штатный провайдер OpenAI, выполнен выход из аккаунта Desktop.", result.Message);
        Assert.False(File.Exists(authPath));
        Assert.False(result.ConnectionVerified);
        var config = Toml.ToModel(File.ReadAllText(configPath));
        foreach (var key in new[] { "model_provider", "model", "model_reasoning_effort", "model_verbosity" })
        {
            Assert.False(config.ContainsKey(key));
        }

        var providers = Assert.IsType<TomlTable>(config["model_providers"]);
        Assert.False(providers.ContainsKey("codex-lb"));
        Assert.Equal("https://previous.example.test", ((TomlTable)providers["previous-custom"])["base_url"]);
        Assert.Equal(true, config["unrelated"]);
        Assert.Null(new CodexEnvEditor().GetApiKey(File.ReadAllText(envPath)));
        Assert.Contains("OTHER_KEY=\"keep\"", File.ReadAllText(envPath));
        Assert.False(Directory.Exists(environment.Paths.PrivateProfileHome));
        Assert.False(Directory.Exists(ownedPackage));
        Assert.True(File.Exists(Path.Combine(otherPackage, "keep.txt")));
        Assert.True(Directory.Exists(previousSource));
        Assert.False(Directory.Exists(legacyDirectory));
        Assert.Equal("preserved notes", File.ReadAllText(unrelatedRecoveryFile));
        Assert.False(File.Exists(Path.Combine(environment.Paths.CodexHome, ".OpencodeEtProxy-codex", "state.json")));
        var catalog = JsonNode.Parse(File.ReadAllText(Path.Combine(environment.Paths.UserProfile, ".agents", "plugins", "marketplace.json")))!;
        Assert.Equal("unrelated-plugin", (string?)Assert.Single(catalog["plugins"]!.AsArray())!["name"]);
        Assert.Equal(false, ((TomlTable)((TomlTable)config["plugins"])["unrelated@personal"])["enabled"]);
        foreach (var relative in preserved)
        {
            Assert.Equal("synthetic-preserved-data", File.ReadAllText(Path.Combine(environment.Paths.CodexHome, relative)));
        }

        Assert.Empty(environment.HttpHandler.Requests);
        Assert.All(environment.ProcessRunner.Calls, call =>
        {
            Assert.Equal(environment.DesktopLocator.Installation!.CliPath, call.Executable);
            Assert.Equal(environment.Paths.CodexHome, call.Environment!["CODEX_HOME"]);
        });
        Assert.False((await environment.CreateService().DetectAsync(CancellationToken.None)).HasCustomSetup);
    }

    [Fact]
    public async Task ResetAsync_RunningDesktopDoesNotWriteOrQueryAndCanBeRetried()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "saved-key");
        environment.WritePrivateProfile("https://old.example.test", "private-key");
        environment.ProcessChecker.Running = true;
        var before = Directory.GetFiles(environment.Root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        var service = environment.CreateService();

        var blocked = await service.ResetAsync(CancellationToken.None);

        Assert.False(blocked.Success);
        Assert.True(blocked.RequiresDesktopClosed);
        Assert.Contains("Закройте ChatGPT Desktop", blocked.Message);
        Assert.Equal(before.Keys.Order(), Directory.GetFiles(environment.Root, "*", SearchOption.AllDirectories).Order());
        foreach (var file in before)
        {
            Assert.Equal(file.Value, File.ReadAllBytes(file.Key));
        }

        Assert.Empty(environment.HttpHandler.Requests);
        Assert.Empty(environment.ProcessRunner.Calls);
        environment.ProcessChecker.Running = false;
        Assert.True((await service.ResetAsync(CancellationToken.None)).Success);
        Assert.True((await service.ResetAsync(CancellationToken.None)).Success);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingReset_RollsForwardCurrentFilesBeforeRetryOrLaterSave(bool saveAfterFailure)
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "old-key");
        environment.WritePrivateProfile("https://old.example.test", "private-key");
        environment.WriteMarketplaceRegistration(false, true);
        environment.ProcessRunner.Handler = (_, _) => Task.FromResult(new ProcessResult(1, "", "synthetic-failure"));
        var service = environment.CreateService();

        var failed = await service.ResetAsync(CancellationToken.None);

        Assert.False(failed.Success);
        var journalPath = Path.Combine(environment.Paths.WorkingDirectory, "recovery", "reset-intent.json");
        var journal = File.ReadAllText(journalPath);
        Assert.DoesNotContain("old-key", journal);
        Assert.DoesNotContain("private-key", journal);
        Assert.True((await service.DetectAsync(CancellationToken.None)).HasCustomSetup);
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        File.AppendAllText(configPath, "\r\n[unrelated_after_failure]\r\nvalue = \"keep-current\"\r\n");
        environment.ProcessRunner.Handler = (call, _) => Task.FromResult(RemoveRegistration(environment, call));

        var completed = saveAfterFailure
            ? await service.ApplyAsync(new DesktopSetupRequest("https://replacement.example.test", "replacement-key", false, false), CancellationToken.None)
            : await service.ResetAsync(CancellationToken.None);

        Assert.True(completed.Success, completed.Message);
        Assert.False(File.Exists(journalPath));
        Assert.Contains("keep-current", File.ReadAllText(configPath));
        Assert.False(Directory.Exists(environment.Paths.PrivateProfileHome));
        var keyPath = Path.Combine(environment.Paths.CodexHome, ".env");
        Assert.Equal(saveAfterFailure ? "replacement-key" : null, new CodexEnvEditor().GetApiKey(File.ReadAllText(keyPath)));
        Assert.Equal(saveAfterFailure ? 2 : 0, environment.HttpHandler.Requests.Count);
        if (saveAfterFailure)
        {
            Assert.True((await service.ApplyAsync(new DesktopSetupRequest("https://replacement.example.test", "", true, false), CancellationToken.None)).Success);
            Assert.Equal("replacement-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(keyPath)));
        }
    }

    [Fact]
    public async Task ResetAsync_PendingPluginInstallPreservesCurrentUnrelatedSettingsAcrossRetry()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "old-key");
        environment.WriteMarketplaceRegistration(false, true);
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var recoveryPath = Path.Combine(environment.Paths.WorkingDirectory, "recovery", "plugin-install.json");
        Directory.CreateDirectory(Path.GetDirectoryName(recoveryPath)!);
        File.WriteAllText(recoveryPath, JsonSerializer.Serialize(new
        {
            CodexHome = environment.Paths.CodexHome,
            OriginalConfig = Encoding.UTF8.GetBytes("unrelated = false\r\n"),
            Destination = Path.Combine(environment.Paths.PackageRoot, "0.3.0"),
            Backup = Path.Combine(environment.Paths.PackageRoot, ".previous-interrupted"),
            HadPrevious = false
        }));
        File.AppendAllText(configPath, "\r\n[edited_after_install_interrupted]\r\nvalue = \"preserve-current\"\r\n");
        environment.ProcessRunner.Handler = (_, _) => Task.FromResult(new ProcessResult(1, "", "synthetic-failure"));
        var service = environment.CreateService();

        var failed = await service.ResetAsync(CancellationToken.None);

        Assert.False(failed.Success);
        Assert.Contains("preserve-current", File.ReadAllText(configPath));
        Assert.Contains("unrelated = true", File.ReadAllText(configPath));
        Assert.False(File.Exists(recoveryPath));
        Assert.True((await service.DetectAsync(CancellationToken.None)).HasCustomSetup);
        environment.ProcessRunner.Handler = (call, _) => Task.FromResult(RemoveRegistration(environment, call));

        var completed = await service.ResetAsync(CancellationToken.None);

        Assert.True(completed.Success, completed.Message);
        Assert.Contains("preserve-current", File.ReadAllText(configPath));
        Assert.Contains("unrelated = true", File.ReadAllText(configPath));
        Assert.False((await service.DetectAsync(CancellationToken.None)).HasCustomSetup);
        Assert.Empty(environment.HttpHandler.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResetAsync_PendingPluginInstallPreservesCurrentConfigAndRecoversMovedPackageForRemoval(bool previousPackageMoved)
    {
        using var environment = new SetupTestEnvironment();
        Directory.CreateDirectory(environment.Paths.CodexHome);
        var previousSource = environment.WriteMarketplaceRegistration(false, true);
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var destination = Path.Combine(environment.Paths.PackageRoot, "0.3.0");
        var backup = Path.Combine(environment.Paths.PackageRoot, ".previous-interrupted");
        if (previousPackageMoved)
        {
            Directory.CreateDirectory(destination);
            Directory.Move(previousSource, Path.Combine(destination, "marketplace"));
            File.WriteAllText(Path.Combine(destination, ".luna-desktop-setup-package.json"), "{\"application\":\"LunaDesktopSetup\",\"version\":\"0.3.0\"}");
            var config = Toml.ToModel(File.ReadAllText(configPath));
            ((TomlTable)((TomlTable)config["marketplaces"])["custom-provider-local"])["source"] = Path.Combine(destination, "marketplace");
            File.WriteAllText(configPath, Toml.FromModel(config));
        }

        var originalConfig = previousPackageMoved ? File.ReadAllBytes(configPath) : null;
        File.AppendAllText(configPath, "\r\n[edited_after_install_interrupted]\r\nvalue = \"preserve-current\"\r\n");
        if (previousPackageMoved)
        {
            Directory.Move(destination, backup);
        }

        var recoveryPath = Path.Combine(environment.Paths.WorkingDirectory, "recovery", "plugin-install.json");
        Directory.CreateDirectory(Path.GetDirectoryName(recoveryPath)!);
        File.WriteAllText(recoveryPath, JsonSerializer.Serialize(new
        {
            CodexHome = environment.Paths.CodexHome,
            OriginalConfig = originalConfig,
            Destination = destination,
            Backup = backup,
            HadPrevious = previousPackageMoved
        }));
        environment.ProcessRunner.Handler = (call, _) => Task.FromResult(RemoveRegistration(environment, call));

        var result = await environment.CreateService().ResetAsync(CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Contains("preserve-current", File.ReadAllText(configPath));
        Assert.False(File.Exists(recoveryPath));
        Assert.False(Directory.Exists(destination));
        Assert.False(Directory.Exists(backup));
        Assert.False((await environment.CreateService().DetectAsync(CancellationToken.None)).HasCustomSetup);
        Assert.Empty(environment.HttpHandler.Requests);
    }

    [Fact]
    public async Task ResetAsync_RequiresDesktopForSignOutAndPreservesUnknownPrivateData()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "saved-key");
        var installation = environment.DesktopLocator.Installation;
        environment.DesktopLocator.Installation = null;
        var service = environment.CreateService();
        var missingDesktop = await service.ResetAsync(CancellationToken.None);
        Assert.False(missingDesktop.Success);
        Assert.True((await service.DetectAsync(CancellationToken.None)).Provider.IsActive);
        environment.DesktopLocator.Installation = installation;
        environment.WriteProvider("https://old.example.test", "saved-key");
        environment.WritePrivateProfile("https://old.example.test", "private-key");
        var unknown = Path.Combine(environment.Paths.PrivateProfileHome, "keep.txt");
        File.WriteAllText(unknown, "unknown-data");
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var before = File.ReadAllBytes(configPath);

        var failed = await service.ResetAsync(CancellationToken.None);

        Assert.False(failed.Success);
        Assert.Equal(before, File.ReadAllBytes(configPath));
        Assert.Equal("unknown-data", File.ReadAllText(unknown));
        Assert.Empty(environment.HttpHandler.Requests);
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task ResetAsync_PendingIntentForDifferentHomeDoesNotWriteCurrentSettings()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "saved-key");
        var journalPath = Path.Combine(environment.Paths.WorkingDirectory, "recovery", "reset-intent.json");
        Directory.CreateDirectory(Path.GetDirectoryName(journalPath)!);
        File.WriteAllText(journalPath, JsonSerializer.Serialize(new { Version = 1, Paths = environment.Paths with { CodexHome = Path.Combine(environment.Root, "different") } }));
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var before = File.ReadAllBytes(configPath);

        var result = await environment.CreateService().ResetAsync(CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(before, File.ReadAllBytes(configPath));
        Assert.Empty(environment.HttpHandler.Requests);
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task ResetAsync_PrivateOnlySetupPreservesUnrelatedInlineProviderAndNoLongerReportsOwnState()
    {
        using var environment = new SetupTestEnvironment();
        Directory.CreateDirectory(environment.Paths.CodexHome);
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        const string preserved = "model_providers = { other = { base_url = 'https://other.example.test' } }\r\n";
        File.WriteAllText(configPath, "model_provider = 'other'\r\n" + preserved);
        environment.WritePrivateProfile("https://old.example.test", "private-key");
        var service = environment.CreateService();
        Assert.True((await service.DetectAsync(CancellationToken.None)).HasCustomSetup);

        var result = await service.ResetAsync(CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Equal(preserved, File.ReadAllText(configPath));
        Assert.False((await service.DetectAsync(CancellationToken.None)).HasCustomSetup);
        Assert.Equal(new[] { "logout" }, Assert.Single(environment.ProcessRunner.Calls).Arguments);
        Assert.Empty(environment.HttpHandler.Requests);
    }

    [Fact]
    public async Task DetectAsync_UnreadableProviderStatusRemainsUnknownAndReadOnly()
    {
        using var environment = new SetupTestEnvironment();
        Directory.CreateDirectory(environment.Paths.CodexHome);
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        File.WriteAllText(configPath, "invalid = [");
        var before = File.ReadAllBytes(configPath);

        var state = await environment.CreateService().DetectAsync(CancellationToken.None);

        Assert.False(state.Provider.StatusKnown);
        Assert.Equal(before, File.ReadAllBytes(configPath));
        Assert.Empty(environment.ProcessRunner.Calls);
        Assert.Empty(environment.HttpHandler.Requests);
    }

    private static string WriteLegacyPlugin(SetupTestEnvironment environment)
    {
        var directory = Path.Combine(environment.Paths.UserProfile, "plugins", "codex-lb-limits");
        Directory.CreateDirectory(Path.Combine(directory, ".codex-plugin"));
        File.WriteAllText(Path.Combine(directory, ".opencode-et-proxy-plugin.json"), "{\"owner\":\"OpencodeEtProxy\",\"version\":1}");
        File.WriteAllText(Path.Combine(directory, ".codex-plugin", "plugin.json"), "{\"name\":\"codex-lb-limits\"}");
        var catalogPath = Path.Combine(environment.Paths.UserProfile, ".agents", "plugins", "marketplace.json");
        Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
        File.WriteAllText(catalogPath, "{\"name\":\"personal\",\"plugins\":[{\"name\":\"codex-lb-limits\",\"source\":{\"source\":\"local\",\"path\":\"./plugins/codex-lb-limits\"}},{\"name\":\"unrelated-plugin\"}]}");
        File.AppendAllText(Path.Combine(environment.Paths.CodexHome, "config.toml"), "\r\n[plugins.\"codex-lb-limits@personal\"]\r\nenabled = true\r\n");
        return directory;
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

        File.WriteAllText(configPath, Toml.FromModel(config), new UTF8Encoding(false));
        return new ProcessResult(0, "{}", "");
    }
}
