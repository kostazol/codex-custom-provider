using System.Diagnostics;
using System.Text.Json;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.Processes;
using Tomlyn;
using Tomlyn.Model;

namespace LunaDesktopSetup.Core.Tests;

public sealed class DesktopLivePluginTests
{
    [Fact]
    public async Task InstallPluginAsync_RunningDesktopReusesPrivateCredentialsAndPreservesProviderAndDraft()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://main.example.test", "main-key");
        environment.WritePrivateProfile("https://private.example.test", "private-key");
        environment.ProcessChecker.Running = true;
        var protectedFiles = Directory.GetFiles(environment.Paths.CodexHome).Concat(Directory.GetFiles(environment.Paths.PrivateProfileHome)).ToDictionary(path => path, File.ReadAllBytes);

        var result = await environment.CreateService().InstallPluginAsync(new DesktopSetupRequest("broken server address", "invalid draft key", false, false), CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.True(result.PluginInstalled);
        Assert.False(result.ProviderApplied);
        Assert.False(result.PrivateProfileApplied);
        Assert.Equal("private.example.test", Assert.Single(environment.HttpHandler.Requests).Host);
        Assert.Equal("private-key", Assert.Single(environment.HttpHandler.Keys));
        Assert.All(protectedFiles, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
        Assert.DoesNotContain("Закройте", result.Message);
        Assert.DoesNotContain(environment.ProcessRunner.Calls, call => call.Arguments.Contains("logout"));
    }

    [Fact]
    public async Task InstallPluginAsync_RunningDesktopPublishesFreshPrivateProfileAndReusesImmutablePackage()
    {
        using var environment = new SetupTestEnvironment();
        environment.ProcessChecker.Running = true;
        var service = environment.CreateService();

        var first = await service.InstallPluginAsync(new DesktopSetupRequest("https://fresh.example.test", "fresh-key", false, false), CancellationToken.None);

        Assert.True(first.Success, first.Message);
        Assert.True(first.PrivateProfileApplied);
        Assert.False(Directory.Exists(environment.Paths.CodexHome));
        Assert.Equal("fresh-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, ".env"))));
        Assert.Empty(Directory.EnumerateDirectories(environment.Root, "private-profile.staging-*"));
        var worker = Path.Combine(environment.Paths.PackageRoot, "0.3.0", "marketplace", "plugins", "custom-provider-limits", "bin", "OpencodeEtProxy.exe");
        var original = File.ReadAllBytes(worker);
        using (new FileStream(worker, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var second = await service.InstallPluginAsync(new DesktopSetupRequest("https://different-draft.example.test", "different-key", false, false), CancellationToken.None);
            Assert.True(second.Success, second.Message);
            Assert.False(second.PrivateProfileApplied);
            Assert.Equal(original, File.ReadAllBytes(worker));
        }

        Assert.Empty(Directory.EnumerateDirectories(environment.Paths.PackageRoot, ".previous-*"));
        Assert.All(environment.HttpHandler.Requests, uri => Assert.Equal("fresh.example.test", uri.Host));
        Assert.All(environment.HttpHandler.Keys, key => Assert.Equal("fresh-key", key));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstallPluginAsync_RunningDesktopDoesNotExecutePendingClosedWorkflow(bool pluginRecovery)
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://saved.example.test", "saved-key");
        environment.ProcessChecker.Running = true;
        var directory = Path.Combine(environment.Paths.WorkingDirectory, "recovery");
        Directory.CreateDirectory(directory);
        var name = pluginRecovery ? "plugin-install.json" : "reset-intent.json";
        File.WriteAllText(Path.Combine(directory, name), pluginRecovery ? "{}" : JsonSerializer.Serialize(new { Version = 2, environment.Paths, Action = 4 }));
        var before = Directory.GetFiles(environment.Root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);

        var result = await environment.CreateService().InstallPluginAsync(new DesktopSetupRequest("https://saved.example.test", "new-key", false, false), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("Предыдущее", result.Message);
        Assert.Equal(before.Keys.Order(), Directory.GetFiles(environment.Root, "*", SearchOption.AllDirectories).Order());
        Assert.All(before, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
        Assert.Empty(environment.HttpHandler.Requests);
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task InstallPluginAsync_LiveCliFailurePreservesConcurrentDesktopConfiguration()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://saved.example.test", "saved-key");
        environment.WritePrivateProfile("https://saved.example.test", "saved-key");
        environment.ProcessChecker.Running = true;
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var initial = "desktop_setting = \"before\"\r\n" + File.ReadAllText(configPath);
        File.WriteAllText(configPath, initial);
        var normal = environment.ProcessRunner.Handler;
        environment.ProcessRunner.Handler = (call, cancellationToken) =>
        {
            if (call.Arguments.Take(2).SequenceEqual(["plugin", "add"]))
            {
                File.WriteAllText(configPath, initial.Replace("desktop_setting = \"before\"", "desktop_setting = \"after\"", StringComparison.Ordinal));
                return Task.FromResult(new ProcessResult(1, "", "synthetic-error"));
            }

            return normal(call, cancellationToken);
        };
        var service = environment.CreateService();

        var failed = await service.InstallPluginAsync(new DesktopSetupRequest("https://saved.example.test", "", true, false), CancellationToken.None);

        Assert.False(failed.Success);
        Assert.Contains("desktop_setting = \"after\"", File.ReadAllText(configPath));
        Assert.False(File.Exists(Path.Combine(environment.Paths.WorkingDirectory, "recovery", "plugin-install.json")));
        environment.ProcessRunner.Handler = normal;
        Assert.True((await service.InstallPluginAsync(new DesktopSetupRequest("https://saved.example.test", "", true, false), CancellationToken.None)).Success);
        Assert.Contains("desktop_setting = \"after\"", File.ReadAllText(configPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstallPluginAsync_RecoversAtomicFreshProfilePublication(bool completeStage)
    {
        using var environment = new SetupTestEnvironment();
        environment.WritePrivateProfile("https://staged.example.test", "staged-key");
        var stage = environment.Paths.PrivateProfileHome + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.Move(environment.Paths.PrivateProfileHome, stage);
        if (!completeStage)
        {
            File.Delete(Path.Combine(stage, "config.toml"));
        }

        var recoveryDirectory = Path.Combine(environment.Paths.WorkingDirectory, "recovery");
        Directory.CreateDirectory(recoveryDirectory);
        var recoveryPath = Path.Combine(recoveryDirectory, "private-profile.json");
        File.WriteAllText(recoveryPath, JsonSerializer.Serialize(new { ProfileHome = environment.Paths.PrivateProfileHome, OriginalConfig = (byte[]?)null, OriginalEnv = (byte[]?)null, StagingHome = stage }));
        environment.ProcessChecker.Running = true;

        var installed = await environment.CreateService().InstallPluginAsync(new DesktopSetupRequest("https://fresh.example.test", "fresh-key", false, false), CancellationToken.None);

        Assert.True(installed.Success, installed.Message);
        Assert.False(Directory.Exists(stage));
        Assert.False(File.Exists(recoveryPath));
        Assert.Equal(completeStage ? "staged-key" : "fresh-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, ".env"))));
        Assert.False(Directory.Exists(environment.Paths.CodexHome));
    }

    [Fact]
    public async Task ResetAsync_CleansPendingFreshProfileStageWithoutRetainingItsKey()
    {
        using var environment = new SetupTestEnvironment();
        environment.WritePrivateProfile("https://staged.example.test", "staged-key");
        var stage = environment.Paths.PrivateProfileHome + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.Move(environment.Paths.PrivateProfileHome, stage);
        var directory = Path.Combine(environment.Paths.WorkingDirectory, "recovery");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "private-profile.json"), JsonSerializer.Serialize(new { ProfileHome = environment.Paths.PrivateProfileHome, OriginalConfig = (byte[]?)null, OriginalEnv = (byte[]?)null, StagingHome = stage }));

        var cleared = await environment.CreateService().ResetAsync(CancellationToken.None);

        Assert.True(cleared.Success, cleared.Message);
        Assert.False(Directory.Exists(stage));
        Assert.False(Directory.Exists(environment.Paths.PrivateProfileHome));
    }

    [Theory]
    [InlineData("config.toml", false)]
    [InlineData(".env", false)]
    [InlineData("config.toml", true)]
    [InlineData(".env", true)]
    public async Task RecoverPublicationAsync_CleansAtomicWriterTemporaryFilesAfterCrash(string target, bool fullCleanup)
    {
        using var environment = new SetupTestEnvironment();
        environment.WritePrivateProfile("https://staged.example.test", "staged-key");
        var stage = environment.Paths.PrivateProfileHome + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.Move(environment.Paths.PrivateProfileHome, stage);
        if (target == "config.toml")
        {
            File.Delete(Path.Combine(stage, ".env"));
        }

        var temporary = Path.Combine(stage, "." + target + "." + Guid.NewGuid().ToString("N") + ".tmp");
        File.Move(Path.Combine(stage, target), temporary);
        var recoveryDirectory = Path.Combine(environment.Paths.WorkingDirectory, "recovery");
        Directory.CreateDirectory(recoveryDirectory);
        var recoveryPath = Path.Combine(recoveryDirectory, "private-profile.json");
        File.WriteAllText(recoveryPath, JsonSerializer.Serialize(new { ProfileHome = environment.Paths.PrivateProfileHome, OriginalConfig = (byte[]?)null, OriginalEnv = (byte[]?)null, StagingHome = stage }));
        environment.ProcessChecker.Running = !fullCleanup;
        var service = environment.CreateService();

        var result = fullCleanup ? await service.ResetAsync(CancellationToken.None) : await service.InstallPluginAsync(new DesktopSetupRequest("https://fresh.example.test", "fresh-key", false, false), CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.False(Directory.Exists(stage));
        Assert.False(File.Exists(recoveryPath));
        Assert.False(File.Exists(temporary));
        if (fullCleanup)
        {
            Assert.False(Directory.Exists(environment.Paths.PrivateProfileHome));
        }
        else
        {
            Assert.Equal("fresh-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, ".env"))));
        }
    }

    [Theory]
    [InlineData(".config.toml.not-a-guid.tmp", false)]
    [InlineData("..env.0123456789abcdef0123456789abcdef.tmp.backup", false)]
    [InlineData(".config.toml.0123456789abcdef0123456789abcdef.tmp", true)]
    public async Task InstallPluginAsync_PublicationRecoveryPreservesUnknownStagingEntries(string name, bool directory)
    {
        using var environment = new SetupTestEnvironment();
        environment.WritePrivateProfile("https://staged.example.test", "staged-key");
        var stage = environment.Paths.PrivateProfileHome + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.Move(environment.Paths.PrivateProfileHome, stage);
        var temporary = Path.Combine(stage, "..env." + Guid.NewGuid().ToString("N") + ".tmp");
        File.WriteAllText(temporary, "interrupted-key-write");
        var unknown = Path.Combine(stage, name);
        if (directory)
        {
            Directory.CreateDirectory(unknown);
            File.WriteAllText(Path.Combine(unknown, "preserve-file"), "unknown-content");
        }
        else
        {
            File.WriteAllText(unknown, "unknown-content");
        }

        var recoveryDirectory = Path.Combine(environment.Paths.WorkingDirectory, "recovery");
        Directory.CreateDirectory(recoveryDirectory);
        var recoveryPath = Path.Combine(recoveryDirectory, "private-profile.json");
        File.WriteAllText(recoveryPath, JsonSerializer.Serialize(new { ProfileHome = environment.Paths.PrivateProfileHome, OriginalConfig = (byte[]?)null, OriginalEnv = (byte[]?)null, StagingHome = stage }));
        var before = Directory.GetFiles(stage, "*", SearchOption.AllDirectories).Append(recoveryPath).ToDictionary(path => path, File.ReadAllBytes);
        environment.ProcessChecker.Running = true;

        var result = await environment.CreateService().InstallPluginAsync(new DesktopSetupRequest("https://fresh.example.test", "fresh-key", false, false), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("неизвестные данные", result.Message);
        Assert.False(Directory.Exists(environment.Paths.PrivateProfileHome));
        Assert.All(before, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
        Assert.Empty(environment.HttpHandler.Requests);
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task InstallPluginAsync_PublicationRecoveryRejectsAtomicNamedDirectoryLink()
    {
        using var environment = new SetupTestEnvironment();
        environment.WritePrivateProfile("https://staged.example.test", "staged-key");
        var stage = environment.Paths.PrivateProfileHome + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.Move(environment.Paths.PrivateProfileHome, stage);
        var linkedDirectory = Path.Combine(environment.Root, "foreign-directory");
        Directory.CreateDirectory(linkedDirectory);
        var foreignFile = Path.Combine(linkedDirectory, "preserve-file");
        File.WriteAllText(foreignFile, "foreign-content");
        var link = Path.Combine(stage, ".config.toml." + Guid.NewGuid().ToString("N") + ".tmp");
        if (OperatingSystem.IsWindows())
        {
            var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { "/c", "mklink", "/J", link, linkedDirectory })
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start)!;
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, process.ExitCode);
        }
        else
        {
            Directory.CreateSymbolicLink(link, linkedDirectory);
        }

        var recoveryDirectory = Path.Combine(environment.Paths.WorkingDirectory, "recovery");
        Directory.CreateDirectory(recoveryDirectory);
        var recoveryPath = Path.Combine(recoveryDirectory, "private-profile.json");
        File.WriteAllText(recoveryPath, JsonSerializer.Serialize(new { ProfileHome = environment.Paths.PrivateProfileHome, OriginalConfig = (byte[]?)null, OriginalEnv = (byte[]?)null, StagingHome = stage }));
        var originalRecovery = File.ReadAllBytes(recoveryPath);
        environment.ProcessChecker.Running = true;

        var result = await environment.CreateService().InstallPluginAsync(new DesktopSetupRequest("https://fresh.example.test", "fresh-key", false, false), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("неизвестные данные", result.Message);
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
        Assert.Equal("foreign-content", File.ReadAllText(foreignFile));
        Assert.Equal(originalRecovery, File.ReadAllBytes(recoveryPath));
        Assert.False(Directory.Exists(environment.Paths.PrivateProfileHome));
        Assert.Empty(environment.HttpHandler.Requests);
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task RemovePluginAsync_RunningDesktopUnregistersAndDefersPackageDeletion()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://saved.example.test", "main-key");
        environment.WritePrivateProfile("https://saved.example.test", "private-key");
        environment.WriteMarketplaceRegistration(false, true);
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var package = Path.Combine(environment.Paths.PackageRoot, "0.3.0");
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, ".luna-desktop-setup-package.json"), "{\"application\":\"LunaDesktopSetup\",\"version\":\"0.3.0\"}");
        var worker = Path.Combine(package, "held-worker.exe");
        File.WriteAllText(worker, "held-package-file");
        var normal = environment.ProcessRunner.Handler;
        environment.ProcessRunner.Handler = (call, cancellationToken) =>
        {
            var config = Toml.ToModel(File.ReadAllText(configPath));
            if (call.Arguments.Take(2).SequenceEqual(["plugin", "remove"]))
            {
                ((TomlTable)config["plugins"]).Remove("custom-provider-limits@custom-provider-local");
            }
            else if (call.Arguments.Take(3).SequenceEqual(["plugin", "marketplace", "remove"]))
            {
                ((TomlTable)config["marketplaces"]).Remove("custom-provider-local");
            }

            File.WriteAllText(configPath, Toml.FromModel(config));
            return normal(call, cancellationToken);
        };
        environment.ProcessChecker.Running = true;
        var service = environment.CreateService();
        using (new FileStream(worker, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var removed = await service.RemovePluginAsync(CancellationToken.None);
            Assert.True(removed.Success, removed.Message);
            Assert.True(File.Exists(worker));
            Assert.False((await service.DetectAsync(CancellationToken.None)).HasLimitsPlugin);
        }

        Assert.Equal("main-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, ".env"))));
        Assert.Equal("private-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, ".env"))));
        environment.ProcessChecker.Running = false;
        var saved = await service.SaveKeyAsync(new DesktopSetupRequest("https://saved.example.test", "", true, false), CancellationToken.None);
        Assert.True(saved.Success, saved.Message);
        Assert.False(Directory.Exists(environment.Paths.PackageRoot));
    }

    [Fact]
    public async Task SaveKeyAsync_DeferredPackageCleanupRetainsOwnershipAfterLockedChildFailure()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://saved.example.test", "saved-key");
        var package = Path.Combine(environment.Paths.PackageRoot, "0.3.0");
        var bin = Path.Combine(package, "bin");
        Directory.CreateDirectory(bin);
        var marker = Path.Combine(package, ".luna-desktop-setup-package.json");
        File.WriteAllText(marker, "{\"application\":\"LunaDesktopSetup\",\"version\":\"0.3.0\"}");
        var markerBytes = File.ReadAllBytes(marker);
        var worker = Path.Combine(bin, "held-worker.exe");
        File.WriteAllText(worker, "locked-worker");
        var service = environment.CreateService();
        using (new FileStream(worker, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var first = await service.SaveKeyAsync(new DesktopSetupRequest("https://saved.example.test", "replacement-key", false, false), CancellationToken.None);

            Assert.True(first.Success, first.Message);
            Assert.Equal(markerBytes, File.ReadAllBytes(marker));
            Assert.Equal("locked-worker", File.ReadAllText(worker));
        }

        var retry = await service.SaveKeyAsync(new DesktopSetupRequest("https://saved.example.test", "replacement-key", false, false), CancellationToken.None);

        Assert.True(retry.Success, retry.Message);
        Assert.False(Directory.Exists(environment.Paths.PackageRoot));
    }

    [Fact]
    public async Task SaveKeyAsync_DeferredPackageCleanupRetainsOwnershipAfterReadOnlyChildFailure()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://saved.example.test", "saved-key");
        var package = Path.Combine(environment.Paths.PackageRoot, "0.3.0");
        var content = Path.Combine(package, "content");
        Directory.CreateDirectory(content);
        var marker = Path.Combine(package, ".luna-desktop-setup-package.json");
        File.WriteAllText(marker, "{\"application\":\"LunaDesktopSetup\",\"version\":\"0.3.0\"}");
        var markerBytes = File.ReadAllBytes(marker);
        var retainedFile = Path.Combine(content, "read-only-file");
        File.WriteAllText(retainedFile, "read-only-content");
        File.SetAttributes(retainedFile, FileAttributes.ReadOnly);
        var service = environment.CreateService();

        var first = await service.SaveKeyAsync(new DesktopSetupRequest("https://saved.example.test", "replacement-key", false, false), CancellationToken.None);

        Assert.True(first.Success, first.Message);
        Assert.Equal(markerBytes, File.ReadAllBytes(marker));
        Assert.Equal("read-only-content", File.ReadAllText(retainedFile));
        File.SetAttributes(retainedFile, FileAttributes.Normal);

        var retry = await service.SaveKeyAsync(new DesktopSetupRequest("https://saved.example.test", "replacement-key", false, false), CancellationToken.None);

        Assert.True(retry.Success, retry.Message);
        Assert.False(Directory.Exists(environment.Paths.PackageRoot));
    }

    [Fact]
    public async Task InstallPluginAsync_IncompletePackageAfterDeferredCleanupRequiresClosedRepair()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://saved.example.test", "saved-key");
        environment.WritePrivateProfile("https://saved.example.test", "saved-key");
        environment.ProcessChecker.Running = true;
        var service = environment.CreateService();
        var request = new DesktopSetupRequest("https://saved.example.test", "", true, false);
        var installed = await service.InstallPluginAsync(request, CancellationToken.None);
        Assert.True(installed.Success, installed.Message);
        var package = Path.Combine(environment.Paths.PackageRoot, "0.3.0");
        var plugin = Path.Combine(package, "marketplace", "plugins", "custom-provider-limits");
        var marker = Path.Combine(package, ".custom-provider-setup-package.json");
        var worker = Path.Combine(plugin, "bin", "OpencodeEtProxy.exe");
        using (new FileStream(worker, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            environment.ProcessChecker.Running = false;
            var saved = await service.SaveKeyAsync(request, CancellationToken.None);
            Assert.True(saved.Success, saved.Message);
            Assert.True(File.Exists(marker));
            Assert.False(File.Exists(Path.Combine(plugin, "plugin.json")));
            environment.ProcessChecker.Running = true;
            var calls = environment.ProcessRunner.Calls.Count;

            var liveRetry = await service.InstallPluginAsync(request, CancellationToken.None);

            Assert.False(liveRetry.Success);
            Assert.Contains("пакет лимитов повреждён или неполон", liveRetry.Message);
            Assert.Contains("Закройте ChatGPT Desktop и повторите установку", liveRetry.Message);
            Assert.Equal(calls, environment.ProcessRunner.Calls.Count);
            Assert.True(File.Exists(marker));
            Assert.True(File.Exists(worker));
        }

        environment.ProcessChecker.Running = false;
        var repaired = await service.InstallPluginAsync(request, CancellationToken.None);

        Assert.True(repaired.Success, repaired.Message);
        Assert.True(File.Exists(Path.Combine(plugin, "plugin.json")));
        Assert.True(File.Exists(worker));
    }

    [Fact]
    public async Task SaveKeyAsync_DeferredPackageCleanupPreservesUnknownMarketplace()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://saved.example.test", "saved-key");
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        File.AppendAllText(configPath, "\r\n[marketplaces.custom-provider-local]\r\nsource_type = \"git\"\r\nsource = \"https://marketplace.example.test/repo\"\r\n");
        var original = File.ReadAllBytes(configPath);
        Directory.CreateDirectory(environment.Paths.PackageRoot);
        var package = Path.Combine(environment.Paths.PackageRoot, "unrelated-file");
        File.WriteAllText(package, "preserve-this-file");

        var saved = await environment.CreateService().SaveKeyAsync(new DesktopSetupRequest("https://saved.example.test", "replacement-key", false, false), CancellationToken.None);

        Assert.True(saved.Success, saved.Message);
        Assert.Equal(original, File.ReadAllBytes(configPath));
        Assert.Equal("preserve-this-file", File.ReadAllText(package));
    }

    [Fact]
    public async Task RemovePluginAsync_InvalidLegacyOwnershipPreservesFiles()
    {
        using var environment = new SetupTestEnvironment();
        environment.ProcessChecker.Running = true;
        var directory = Path.Combine(environment.Paths.UserProfile, "plugins", CodexPluginInstaller.PluginName);
        Directory.CreateDirectory(directory);
        var marker = Path.Combine(directory, ".opencode-et-proxy-plugin.json");
        File.WriteAllText(marker, "{}");

        var removed = await environment.CreateService().RemovePluginAsync(CancellationToken.None);

        Assert.False(removed.Success);
        Assert.Empty(environment.ProcessRunner.Calls);
        Assert.Equal("{}", File.ReadAllText(marker));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovePluginAsync_RunningDesktopRemovesLegacyRegistrationAndDefersOwnedCleanup(bool registered)
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://main.example.test", "main-key");
        environment.WritePrivateProfile("https://private.example.test", "private-key");
        environment.WriteMarketplaceRegistration(false, true);
        environment.ProcessChecker.Running = true;
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var authPath = Path.Combine(environment.Paths.CodexHome, "auth.json");
        File.WriteAllText(authPath, "synthetic retained authentication");
        var retainedFiles = Directory.GetFiles(environment.Paths.PrivateProfileHome).Append(authPath).Append(Path.Combine(environment.Paths.CodexHome, ".env")).ToDictionary(path => path, File.ReadAllBytes);
        var legacyDirectory = Path.Combine(environment.Paths.UserProfile, "plugins", CodexPluginInstaller.PluginName);
        Directory.CreateDirectory(Path.Combine(legacyDirectory, ".codex-plugin"));
        File.WriteAllText(Path.Combine(legacyDirectory, ".opencode-et-proxy-plugin.json"), """{"owner":"OpencodeEtProxy","version":1}""");
        File.WriteAllText(Path.Combine(legacyDirectory, ".codex-plugin", "plugin.json"), """{"name":"codex-lb-limits"}""");
        var catalogPath = Path.Combine(environment.Paths.UserProfile, ".agents", "plugins", "marketplace.json");
        Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
        File.WriteAllText(catalogPath, """{"name":"personal","plugins":[{"name":"codex-lb-limits","source":{"source":"local","path":"./plugins/codex-lb-limits"}},{"name":"unrelated-plugin"}]}""");
        if (registered)
        {
            File.AppendAllText(configPath, "\r\n[plugins.\"codex-lb-limits@personal\"]\r\nenabled = true\r\n");
        }

        File.AppendAllText(configPath, "\r\n[hooks.state.\"codex-lb-limits@personal:hooks/hooks.json:own\"]\r\ntrusted_hash = \"owned-hash\"\r\n\r\n[hooks.state.\"unrelated-hook\"]\r\ntrusted_hash = \"unrelated-hash\"\r\n");
        var rejectLegacyRemoval = registered;
        environment.ProcessRunner.Handler = (call, _) =>
        {
            if (rejectLegacyRemoval && call.Arguments.Take(3).SequenceEqual(["plugin", "remove", "codex-lb-limits@personal"]))
            {
                rejectLegacyRemoval = false;
                return Task.FromResult(new ProcessResult(1, "", "synthetic removal failure"));
            }

            var config = Toml.ToModel(File.ReadAllText(configPath));
            if (call.Arguments.Take(2).SequenceEqual(["plugin", "remove"]) && config["plugins"] is TomlTable plugins)
            {
                plugins.Remove(call.Arguments[2]);
            }
            else if (call.Arguments.Take(3).SequenceEqual(["plugin", "marketplace", "remove"]) && config["marketplaces"] is TomlTable marketplaces)
            {
                marketplaces.Remove(call.Arguments[3]);
            }

            File.WriteAllText(configPath, Toml.FromModel(config));
            return Task.FromResult(new ProcessResult(0, "{}", ""));
        };
        var service = environment.CreateService();
        var before = await service.DetectAsync(CancellationToken.None);
        if (registered)
        {
            var failed = await service.RemovePluginAsync(CancellationToken.None);
            Assert.False(failed.Success);
            Assert.True((await service.DetectAsync(CancellationToken.None)).HasLimitsPlugin);
            Assert.All(retainedFiles, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
        }

        var removed = await service.RemovePluginAsync(CancellationToken.None);
        var repeated = await service.RemovePluginAsync(CancellationToken.None);
        var after = await service.DetectAsync(CancellationToken.None);

        Assert.True(removed.Success, removed.Message);
        Assert.True(repeated.Success, repeated.Message);
        Assert.False(after.HasLimitsPlugin);
        Assert.False(after.Plugin.IsInstalled);
        Assert.Equal(before.Provider, after.Provider);
        Assert.All(retainedFiles, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
        Assert.True(File.Exists(Path.Combine(legacyDirectory, ".opencode-et-proxy-plugin.json")));
        Assert.Contains("owned-hash", File.ReadAllText(configPath));
        var deferred = Path.Combine(environment.Paths.WorkingDirectory, "recovery", "deferred-plugin-cache.json");
        Assert.Equal(new[] { "codex-lb-limits@personal" }, JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(deferred)));
        Assert.Equal(registered ? 2 : 0, environment.ProcessRunner.Calls.Count(call => call.Arguments.Take(3).SequenceEqual(["plugin", "remove", "codex-lb-limits@personal"])));

        environment.ProcessChecker.Running = false;
        var cleaned = await service.RemovePluginAsync(CancellationToken.None);

        Assert.True(cleaned.Success, cleaned.Message);
        Assert.False(Directory.Exists(legacyDirectory));
        Assert.False(File.Exists(deferred));
        Assert.DoesNotContain("owned-hash", File.ReadAllText(configPath));
        Assert.Contains("unrelated-hash", File.ReadAllText(configPath));
        Assert.DoesNotContain("codex-lb-limits", File.ReadAllText(catalogPath));
        Assert.Contains("unrelated-plugin", File.ReadAllText(catalogPath));
        Assert.All(retainedFiles, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
    }
}
