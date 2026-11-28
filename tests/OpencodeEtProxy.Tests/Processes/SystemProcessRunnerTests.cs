using OpencodeEtProxy.Processes;

namespace OpencodeEtProxy.Tests.Processes;

[Collection("Codex environment")]
public sealed class SystemProcessRunnerTests
{
    [WindowsTheory]
    [InlineData(".cmd", false)]
    [InlineData(".cmd", true)]
    [InlineData(".bat", false)]
    [InlineData(".bat", true)]
    public async Task CommandScript_PathAndArgumentsWithSpaces_PreserveQuoting(string extension, bool interactive)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"CLI launcher & test {Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var executable = Path.Combine(directory, "client launcher" + extension);
            await File.WriteAllTextAsync(executable, "@echo off\r\nif not \"%~1\"==\"--version\" exit /b 21\r\nif not \"%~2\"==\"two words\" exit /b 22\r\necho 1.18.29\r\nexit /b 0\r\n");
            var runner = new SystemProcessRunner();
            if (interactive)
            {
                Assert.Equal(0, await runner.RunInteractiveAsync(executable, ["--version", "two words"], directory, null, TimeSpan.FromSeconds(15), CancellationToken.None));
            }
            else
            {
                var result = await runner.RunAsync(executable, ["--version", "two words"], directory, null, TimeSpan.FromSeconds(15), CancellationToken.None);
                Assert.Equal(0, result.ExitCode);
                Assert.Equal("1.18.29", result.StandardOutput.Trim());
                Assert.Empty(result.StandardError);
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
    [WindowsTheory]
    [InlineData("powershell.exe")]
    public async Task CancelledPluginCommand_TerminatesTheStartedProcess(string executable)
    {
        var directory = Path.Combine(Path.GetTempPath(), "plugin-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var pidFile = Path.Combine(directory, "pid.txt");
        var script = Path.Combine(directory, "wait.ps1");
        await File.WriteAllTextAsync(script, "param([string]$PidFile)\nSet-Content -LiteralPath $PidFile -Value $PID\nStart-Sleep -Seconds 60\n");
        using var cancellation = new CancellationTokenSource();
        try
        {
            var running = new SystemProcessRunner().RunAsync(executable, ["-NoProfile", "-NonInteractive", "-File", script, pidFile], directory, null, TimeSpan.FromMinutes(1), cancellation.Token);
            for (var attempt = 0; attempt < 200 && !File.Exists(pidFile); attempt++) await Task.Delay(25);
            Assert.True(File.Exists(pidFile), "Test process did not start.");
            var pid = int.Parse(await File.ReadAllTextAsync(pidFile));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
            try
            {
                using var child = System.Diagnostics.Process.GetProcessById(pid);
                Assert.True(child.HasExited, "Cancelled plugin command is still running.");
            }
            catch (ArgumentException) { } // The process has already left the process table.
        }
        finally
        {
            cancellation.Cancel();
            Directory.Delete(directory, true);
        }
    }
}
