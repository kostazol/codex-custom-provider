using System.ComponentModel;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.Processes;

namespace LunaDesktopSetup.Core.Tests;

public sealed class DesktopLogoutRecoveryTests
{
    [Fact]
    public async Task DeniedLogout_FinalizesSettingsCleanupAndLeavesSignInForManualLogout()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "old-key");
        environment.WritePrivateProfile("https://old.example.test", "private-key");
        var authPath = Path.Combine(environment.Paths.CodexHome, "auth.json");
        File.WriteAllText(authPath, "synthetic-sign-in");
        environment.ProcessRunner.Handler = (_, _) => throw new Win32Exception(5);
        var service = environment.CreateService(captureDiagnostics: true);

        var result = await service.ResetAsync(CancellationToken.None);

        Assert.False(result.Success);
        Assert.True(result.RequiresManualLogout);
        Assert.Contains("Настройки провайдера и лимитов удалены", result.Message);
        Assert.Contains("Выйдите из аккаунта вручную", result.Message);
        Assert.False((await service.DetectAsync(CancellationToken.None)).HasCustomSetup);
        Assert.Equal("synthetic-sign-in", File.ReadAllText(authPath));
        Assert.False(Directory.Exists(environment.Paths.PrivateProfileHome));
        Assert.Equal(new[] { "logout" }, Assert.Single(environment.ProcessRunner.Calls).Arguments);
        Assert.Contains("Win32 code: 5", result.DiagnosticReport);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PendingFullCleanup_HandlesDeniedLogoutOnceAndAllowsProviderInstall(bool resumeWithCleanup)
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://old.example.test", "old-key");
        environment.ProcessRunner.Handler = (_, _) => Task.FromResult(new ProcessResult(1, "", ""));
        var service = environment.CreateService();
        var request = new DesktopSetupRequest("https://replacement.example.test", "replacement-key", false, false);
        var journal = Path.Combine(environment.Paths.WorkingDirectory, "recovery", "reset-intent.json");

        Assert.False((await service.ResetAsync(CancellationToken.None)).Success);
        Assert.True(File.Exists(journal));
        environment.ProcessRunner.Handler = (_, _) => throw new Win32Exception(5);

        var retry = resumeWithCleanup
            ? await service.ResetAsync(CancellationToken.None)
            : await service.ApplyAsync(request, CancellationToken.None);

        Assert.Equal(!resumeWithCleanup, retry.Success);
        Assert.True(retry.RequiresManualLogout);
        Assert.Contains("Выйдите из аккаунта вручную", retry.Message);
        Assert.False(File.Exists(journal));
        if (resumeWithCleanup)
        {
            var install = await service.ApplyAsync(request, CancellationToken.None);
            Assert.True(install.Success, install.Message);
        }

        Assert.Equal(2, environment.ProcessRunner.Calls.Count);
        Assert.All(environment.ProcessRunner.Calls, call => Assert.Equal(new[] { "logout" }, call.Arguments));
        Assert.True((await service.DetectAsync(CancellationToken.None)).Provider.IsConfigured);
        var keyPath = Path.Combine(environment.Paths.CodexHome, ".env");
        Assert.Equal("replacement-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(keyPath)));
    }
}
