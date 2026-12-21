using OpencodeEtProxy.Processes;

namespace LunaDesktopSetup.Core.Tests;

public sealed class DesktopSetupDiagnosticsTests
{
    [Theory]
    [InlineData(true, "FullCleanup")]
    [InlineData(false, "InstallProvider")]
    public async Task CorruptPendingAction_ReturnsDiagnosticAndPreservesSavedData(bool reset, string operation)
    {
        using var environment = new SetupTestEnvironment();
        var journal = Path.Combine(environment.Paths.WorkingDirectory, "recovery", "reset-intent.json");
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        const string contents = """{"synthetic-private-value": !}""";
        File.WriteAllText(journal, contents);
        var service = environment.CreateService(captureDiagnostics: true);

        var result = reset
            ? await service.ResetAsync(CancellationToken.None)
            : await service.ApplyAsync(new DesktopSetupRequest("https://provider.example", "synthetic-request-key", false, false), CancellationToken.None);

        Assert.False(result.Success);
        var report = Assert.IsType<string>(result.DiagnosticReport);
        Assert.False(Directory.Exists(Path.Combine(environment.Paths.WorkingDirectory, "logs")));
        Assert.Contains("Operation: " + operation, report);
        Assert.Contains("Stage: ResumePreviousAction", report);
        Assert.Contains("JsonException", report);
        Assert.Contains("DesktopLifecycleJournal.Read", report);
        Assert.Contains("JSON line: 0", report);
        Assert.DoesNotContain("synthetic-private-value", report);
        Assert.DoesNotContain("synthetic-request-key", report);
        Assert.DoesNotContain("provider.example", report);
        Assert.DoesNotContain(environment.Root, report, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(contents, File.ReadAllText(journal));
        Assert.Empty(environment.ProcessRunner.Calls);
    }

    [Fact]
    public async Task FailedLogout_ReturnsExitCodeWithoutProcessOutput()
    {
        using var environment = new SetupTestEnvironment();
        environment.ProcessRunner.Handler = (_, _) =>
            Task.FromResult(new ProcessResult(23, "synthetic-private-output", "synthetic-private-stderr"));

        var result = await environment.CreateService(captureDiagnostics: true).ResetAsync(CancellationToken.None);

        Assert.False(result.Success);
        var report = Assert.IsType<string>(result.DiagnosticReport);
        Assert.False(Directory.Exists(Path.Combine(environment.Paths.WorkingDirectory, "logs")));
        Assert.Contains("Stage: CompleteAction", report);
        Assert.Contains("Process exit code: 23", report);
        Assert.DoesNotContain("synthetic-private-", report);
    }

    [Fact]
    public async Task PreflightFailure_ReturnsInnerExceptionWithoutCreatingWorkingDirectory()
    {
        using var environment = new SetupTestEnvironment();
        environment.DesktopLocator.Locate = _ =>
            throw new InvalidOperationException("synthetic-private-message", new IOException("synthetic-private-inner"));

        var result = await environment.CreateService(captureDiagnostics: true).ResetAsync(CancellationToken.None);

        Assert.False(result.Success);
        var report = Assert.IsType<string>(result.DiagnosticReport);
        Assert.Contains("System.InvalidOperationException", report);
        Assert.Contains("System.IO.IOException", report);
        Assert.DoesNotContain("synthetic-private-", report);
        Assert.False(Directory.Exists(environment.Paths.WorkingDirectory));
    }
}
