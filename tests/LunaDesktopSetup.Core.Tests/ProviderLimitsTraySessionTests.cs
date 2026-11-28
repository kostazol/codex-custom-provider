namespace LunaDesktopSetup.Core.Tests;

public sealed class ProviderLimitsTraySessionTests
{
    [Fact]
    public async Task Instance_RefreshesOnceSupportsCancellationAndStopsWithoutChangingCredentials()
    {
        using var environment = new SetupTestEnvironment();
        environment.WritePrivateProfile("https://saved.example.test", "synthetic-key");
        var retained = Directory.GetFiles(environment.Paths.PrivateProfileHome).ToDictionary(path => path, File.ReadAllBytes);
        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ProviderLimitsTraySession? session = null;
        session = ProviderLimitsTraySession.TryStart(environment.Paths, command =>
        {
            if (command == "refresh")
            {
                refreshed.TrySetResult();
            }
            else
            {
                _ = Task.Run(async () => await session!.DisposeAsync());
            }
        });
        Assert.NotNull(session);
        await using (session)
        {
            Assert.True(ProviderLimitsTraySession.IsRunning(environment.Paths));
            Assert.Null(ProviderLimitsTraySession.TryStart(environment.Paths, _ => throw new InvalidOperationException()));
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProviderLimitsTraySession.RefreshExistingAsync(environment.Paths, cancelled.Token));
            Assert.True(await ProviderLimitsTraySession.RefreshExistingAsync(environment.Paths, CancellationToken.None));
            await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await ProviderLimitsTraySession.StopAndRemoveAsync(environment.Paths, CancellationToken.None);
            Assert.False(ProviderLimitsTraySession.IsRunning(environment.Paths));
            Assert.False(Directory.Exists(Path.Combine(environment.Paths.WorkingDirectory, "tray")));
            Assert.All(retained, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
        }
    }

    [Fact]
    public async Task ResetAsync_StopsTrayBeforeDeletingCredentialsAndPreservesUnrelatedFiles()
    {
        using var environment = new SetupTestEnvironment();
        environment.WriteProvider("https://saved.example.test", "synthetic-main-key");
        environment.WritePrivateProfile("https://saved.example.test", "synthetic-private-key");
        var auth = Path.Combine(environment.Paths.CodexHome, "auth.json");
        File.WriteAllText(auth, "synthetic-sign-in");
        var retained = Path.Combine(environment.Paths.CodexHome, "history.jsonl");
        File.WriteAllText(retained, "retained history");
        var stoppedWithCredentials = false;
        ProviderLimitsTraySession? session = null;
        session = ProviderLimitsTraySession.TryStart(environment.Paths, command =>
        {
            if (command == "stop")
            {
                stoppedWithCredentials = File.Exists(Path.Combine(environment.Paths.PrivateProfileHome, ".env")) && File.Exists(auth);
                _ = Task.Run(async () => await session!.DisposeAsync());
            }
        });
        Assert.NotNull(session);
        await using (session)
        {
            var result = await environment.CreateService().ResetAsync(CancellationToken.None);
            Assert.True(result.Success, result.Message);
            Assert.True(stoppedWithCredentials);
            Assert.False(ProviderLimitsTraySession.IsRunning(environment.Paths));
            Assert.False(Directory.Exists(environment.Paths.PrivateProfileHome));
            Assert.False(File.Exists(auth));
            Assert.Equal("retained history", File.ReadAllText(retained));
        }
    }

    [Fact]
    public async Task Cleanup_RejectsForeignInstanceContentAndRetainsItsFiles()
    {
        using var environment = new SetupTestEnvironment();
        var root = Path.Combine(environment.Paths.WorkingDirectory, "tray");
        Directory.CreateDirectory(root);
        var instance = Path.Combine(root, "instance.lock");
        File.WriteAllText(instance, "unrelated user content");
        var other = Path.Combine(root, "notes.txt");
        File.WriteAllText(other, "preserved");

        var error = await Record.ExceptionAsync(() => ProviderLimitsTraySession.StopAndRemoveAsync(environment.Paths, CancellationToken.None));
        Assert.NotNull(error);
        Assert.Equal("Служебные данные индикатора изменены вручную. Обратитесь за помощью перед повторной настройкой.", error.Message);

        Assert.Equal("unrelated user content", File.ReadAllText(instance));
        Assert.Equal("preserved", File.ReadAllText(other));
    }
}
