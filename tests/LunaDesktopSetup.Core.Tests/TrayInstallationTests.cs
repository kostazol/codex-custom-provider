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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TrayVersionUpgrade_PublishesANewImmutableExecutableAndRepointsAutostart(bool legacyRecord)
    {
        using var environment = new SetupTestEnvironment();
        environment.WritePrivateProfile("https://provider.example.test", "synthetic-key");
        var service = environment.CreateService();
        Assert.True((await service.InstallTrayAsync(true, CancellationToken.None)).Success);
        var previous = ProviderLimitsTrayInstallation.InstalledExecutable(environment.Paths);
        var previousBytes = File.ReadAllBytes(previous);
        var settings = Path.Combine(environment.Paths.WorkingDirectory, "tray", "settings.json");
        var record = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(settings))!.AsObject();
        if (legacyRecord)
        {
            record.Remove("TrayVersion");
            record.Remove("SetupVersion");
            record.Remove("SetupSha256");
        }
        else
        {
            record["TrayVersion"] = ProviderLimitsTrayInstallation.CurrentTrayVersion - 1;
        }

        File.WriteAllText(settings, record.ToJsonString());
        File.AppendAllText(environment.ApplicationExecutable, " updated tray executable");
        Assert.False((await service.DetectAsync(CancellationToken.None)).Tray.IsCurrent);
        Assert.True((await service.InstallTrayAsync(true, CancellationToken.None)).Success);
        var current = ProviderLimitsTrayInstallation.InstalledExecutable(environment.Paths);
        Assert.NotEqual(previous, current);
        Assert.Equal(previousBytes, File.ReadAllBytes(previous));
        Assert.Contains(current, environment.TrayStartup.Command);
        Assert.True((await service.DetectAsync(CancellationToken.None)).Tray.IsCurrent);
    }

    [Fact]
    public async Task SetupOnlyUpdate_LeavesTheRunningTrayAndAutostartOnTheSameExecutable()
    {
        using var environment = new SetupTestEnvironment();
        environment.WritePrivateProfile("https://provider.example.test", "synthetic-key");
        var old = environment.CreateService(applicationVersion: new Version(1, 6, 12));
        Assert.True((await old.InstallTrayAsync(true, CancellationToken.None)).Success);
        var originalTray = ProviderLimitsTrayInstallation.InstalledExecutable(environment.Paths);
        Assert.Equal(originalTray, ProviderLimitsTrayInstallation.InstalledSetupExecutable(environment.Paths));
        var originalStartup = environment.TrayStartup.Command;
        var startupWrites = environment.TrayStartup.Writes;
        var stopRequests = 0;
        ProviderLimitsTraySession? session = null;
        session = ProviderLimitsTraySession.TryStart(environment.Paths, command =>
        {
            if (command == "stop")
            {
                Interlocked.Increment(ref stopRequests);
                _ = Task.Run(async () => await session!.DisposeAsync());
            }
        });
        Assert.NotNull(session);
        await using (session)
        {
            File.AppendAllText(environment.ApplicationExecutable, " setup UI only");
            var newer = environment.CreateService(applicationVersion: new Version(1, 6, 13));
            Assert.True((await newer.RememberSetupForTrayAsync(CancellationToken.None))?.Success);
            var currentSetup = ProviderLimitsTrayInstallation.InstalledSetupExecutable(environment.Paths);
            Assert.NotEqual(originalTray, currentSetup);
            Assert.Equal(File.ReadAllBytes(environment.ApplicationExecutable), File.ReadAllBytes(currentSetup));
            Assert.True((await newer.InstallTrayAsync(true, CancellationToken.None)).Success);
            var state = await newer.DetectAsync(CancellationToken.None);
            Assert.True(state.Tray.IsCurrent);
            Assert.True(state.Tray.IsRunning);
            Assert.Equal(originalTray, ProviderLimitsTrayInstallation.InstalledExecutable(environment.Paths));
            Assert.Equal(originalStartup, environment.TrayStartup.Command);
            Assert.Equal(startupWrites, environment.TrayStartup.Writes);
            Assert.Equal(0, stopRequests);

            File.Copy(originalTray, environment.ApplicationExecutable, overwrite: true);
            Assert.True((await old.RememberSetupForTrayAsync(CancellationToken.None))?.Success);
            File.Delete(environment.ApplicationExecutable);
            Assert.Equal(currentSetup, ProviderLimitsTrayInstallation.InstalledSetupExecutable(environment.Paths));
        }
    }

    [Fact]
    public async Task SetupLauncher_RejectsATamperedCachedExecutableWithoutObsoletingTheTray()
    {
        using var environment = new SetupTestEnvironment();
        environment.WritePrivateProfile("https://provider.example.test", "synthetic-key");
        var old = environment.CreateService(applicationVersion: new Version(1, 6, 12));
        Assert.True((await old.InstallTrayAsync(false, CancellationToken.None)).Success);
        File.AppendAllText(environment.ApplicationExecutable, " newer settings");
        var newer = environment.CreateService(applicationVersion: new Version(1, 6, 13));
        Assert.True((await newer.RememberSetupForTrayAsync(CancellationToken.None))?.Success);
        var savedSetup = ProviderLimitsTrayInstallation.InstalledSetupExecutable(environment.Paths);
        File.AppendAllText(savedSetup, " altered");

        var error = Record.Exception(() => ProviderLimitsTrayInstallation.InstalledSetupExecutable(environment.Paths));
        Assert.NotNull(error);
        Assert.Contains("копия настроек недоступна или изменена", error.Message);
        Assert.True((await newer.DetectAsync(CancellationToken.None)).Tray.IsCurrent);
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
