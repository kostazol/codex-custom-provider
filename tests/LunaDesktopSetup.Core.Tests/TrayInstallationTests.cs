namespace LunaDesktopSetup.Core.Tests;

public sealed class TrayInstallationTests
{
    [Fact]
    public void NativeStartup_RejectsOversizedCommandsBeforeAccessingTheRegistry()
    {
        var error = Record.Exception(() => new WindowsProviderLimitsTrayStartup().WriteCommand(new string('x', 261)));
        Assert.NotNull(error);
        Assert.Contains("слишком длинный", error.Message);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ApplyAsync_HonorsIndependentTrayAndAutostartChoices(bool installTray, bool autoStart)
    {
        using var environment = new SetupTestEnvironment();
        var service = environment.CreateService();
        var result = await service.ApplyAsync(new DesktopSetupRequest("https://provider.example.test", "synthetic-key", false, false) { InstallTray = installTray, AutoStartTray = autoStart }, CancellationToken.None);
        Assert.True(result.Success, result.Message);
        var state = await service.DetectAsync(CancellationToken.None);
        Assert.True(state.Provider.IsActive);
        Assert.False(state.HasLimitsPlugin);
        Assert.Equal(installTray, state.Tray.IsInstalled);
        Assert.Equal(installTray, state.Tray.IsCurrent);
        Assert.Equal(installTray && autoStart, state.Tray.AutoStart);
        Assert.Equal(installTray && autoStart, environment.TrayStartup.Command is not null);
        Assert.Equal(installTray, Directory.Exists(Path.Combine(environment.Paths.WorkingDirectory, "application")));
    }

    [Fact]
    public async Task IndependentRemoval_StopsTrayWhileDesktopRunsAndPreservesOtherState()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://provider.example.test", "synthetic-main-key");
        environment.WritePrivateProfile("https://provider.example.test", "synthetic-private-key");
        environment.WriteMarketplaceRegistration(true, true);
        var auth = Path.Combine(environment.Paths.CodexHome, "auth.json");
        File.WriteAllText(auth, "synthetic retained sign-in");
        var retained = Directory.GetFiles(environment.Paths.CodexHome).Concat(Directory.GetFiles(environment.Paths.PrivateProfileHome)).ToDictionary(path => path, File.ReadAllBytes);
        environment.ProcessChecker.Running = true;
        var service = environment.CreateService();
        Assert.True((await service.InstallTrayAsync(true, CancellationToken.None)).Success);
        var installedExecutable = ProviderLimitsTrayInstallation.InstalledExecutable(environment.Paths);
        ProviderLimitsTraySession? session = null;
        session = ProviderLimitsTraySession.TryStart(environment.Paths, command =>
        {
            if (command == "stop")
            {
                _ = Task.Run(async () => await session!.DisposeAsync());
            }
        });
        Assert.NotNull(session);
        await using (session)
        {
            Assert.True((await service.DetectAsync(CancellationToken.None)).Tray.IsRunning);
            var result = await service.RemoveTrayAsync(CancellationToken.None);
            Assert.True(result.Success, result.Message);
            var state = await service.DetectAsync(CancellationToken.None);
            Assert.False(state.Tray.IsInstalled);
            Assert.False(state.Tray.IsRunning);
            Assert.Null(environment.TrayStartup.Command);
            Assert.True(File.Exists(installedExecutable));
            Assert.All(retained, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
            Assert.Empty(environment.ProcessRunner.Calls);
        }
    }

    [Fact]
    public async Task Autostart_TogglesIndependentlyAndSurvivesMovingTheDownloadedRelease()
    {
        using var environment = new SetupTestEnvironment();
        environment.WritePrivateProfile("https://provider.example.test", "synthetic-key");
        var service = environment.CreateService();
        Assert.True((await service.InstallTrayAsync(false, CancellationToken.None)).Success);
        Assert.Null(environment.TrayStartup.Command);
        environment.ProcessChecker.Running = true;
        Assert.True((await service.SetTrayAutoStartAsync(true, CancellationToken.None)).Success);
        var installedExecutable = ProviderLimitsTrayInstallation.InstalledExecutable(environment.Paths);
        Assert.Equal("\"" + installedExecutable + "\" --limits-tray", environment.TrayStartup.Command);
        File.Delete(environment.ApplicationExecutable);
        Assert.True(File.Exists(ProviderLimitsTrayInstallation.InstalledExecutable(environment.Paths)));
        Assert.True((await service.DetectAsync(CancellationToken.None)).Tray.AutoStart);
        Assert.True((await service.SetTrayAutoStartAsync(false, CancellationToken.None)).Success);
        Assert.Null(environment.TrayStartup.Command);
        Assert.True((await service.DetectAsync(CancellationToken.None)).Tray.IsInstalled);
    }

    [Fact]
    public async Task PartialStartupFailure_CanBeRetriedWithoutChangingCredentials()
    {
        using var environment = new SetupTestEnvironment();
        environment.WritePrivateProfile("https://provider.example.test", "synthetic-key");
        var retained = Directory.GetFiles(environment.Paths.PrivateProfileHome).ToDictionary(path => path, File.ReadAllBytes);
        environment.TrayStartup.FailWrites = true;
        var service = environment.CreateService();
        var failed = await service.InstallTrayAsync(true, CancellationToken.None);
        Assert.False(failed.Success);
        Assert.DoesNotContain("synthetic", failed.Message);
        Assert.True((await service.DetectAsync(CancellationToken.None)).Tray.IsInstalled);
        environment.TrayStartup.FailWrites = false;
        Assert.True((await service.InstallTrayAsync(true, CancellationToken.None)).Success);
        Assert.True((await service.DetectAsync(CancellationToken.None)).Tray.AutoStart);
        Assert.All(retained, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
    }

    [Fact]
    public async Task Update_PublishesANewImmutableExecutableAndRepointsAutostart()
    {
        using var environment = new SetupTestEnvironment();
        environment.WritePrivateProfile("https://provider.example.test", "synthetic-key");
        var service = environment.CreateService();
        Assert.True((await service.InstallTrayAsync(true, CancellationToken.None)).Success);
        var previous = ProviderLimitsTrayInstallation.InstalledExecutable(environment.Paths);
        var previousBytes = File.ReadAllBytes(previous);
        File.AppendAllText(environment.ApplicationExecutable, " updated executable");
        Assert.False((await service.DetectAsync(CancellationToken.None)).Tray.IsCurrent);
        Assert.True((await service.InstallTrayAsync(true, CancellationToken.None)).Success);
        var current = ProviderLimitsTrayInstallation.InstalledExecutable(environment.Paths);
        Assert.NotEqual(previous, current);
        Assert.Equal(previousBytes, File.ReadAllBytes(previous));
        Assert.Contains(current, environment.TrayStartup.Command);
        Assert.True((await service.DetectAsync(CancellationToken.None)).Tray.IsCurrent);
    }

    [Fact]
    public async Task ForeignStartupOrSettings_ArePreservedAndReportedSafely()
    {
        using var environment = new SetupTestEnvironment();
        environment.WritePrivateProfile("https://provider.example.test", "synthetic-key");
        environment.TrayStartup.Command = "unrelated program";
        var service = environment.CreateService();
        Assert.False((await service.InstallTrayAsync(true, CancellationToken.None)).Success);
        Assert.Equal("unrelated program", environment.TrayStartup.Command);
        Assert.False(Directory.Exists(Path.Combine(environment.Paths.WorkingDirectory, "application")));
        environment.TrayStartup.Command = null;
        Assert.True((await service.InstallTrayAsync(false, CancellationToken.None)).Success);
        var settings = Path.Combine(environment.Paths.WorkingDirectory, "tray", "settings.json");
        File.WriteAllText(settings, "unrelated user content");
        Assert.False((await service.RemoveTrayAsync(CancellationToken.None)).Success);
        Assert.Equal("unrelated user content", File.ReadAllText(settings));
        Assert.False((await service.DetectAsync(CancellationToken.None)).Tray.StatusKnown);
    }

    [Fact]
    public async Task FullCleanup_RemovesTraySettingsAndAutostartAlongWithOwnedSetup()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://provider.example.test", "synthetic-key");
        var service = environment.CreateService();
        Assert.True((await service.InstallTrayAsync(true, CancellationToken.None)).Success);
        Assert.True((await service.ResetAsync(CancellationToken.None)).Success);
        Assert.Null(environment.TrayStartup.Command);
        Assert.False((await service.DetectAsync(CancellationToken.None)).Tray.IsInstalled);
        Assert.False(Directory.Exists(Path.Combine(environment.Paths.WorkingDirectory, "tray")));
    }
}
