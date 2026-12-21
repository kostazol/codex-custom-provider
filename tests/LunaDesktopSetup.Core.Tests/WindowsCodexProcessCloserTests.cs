using System.Diagnostics;
using LunaDesktopSetup.Core;
using OpencodeEtProxy.Codex;

namespace LunaDesktopSetup.Core.Tests;

public sealed class WindowsCodexProcessCloserTests
{
    [Fact]
    public async Task CloseAsync_TerminatesAConfirmedBlockerAndLeavesAnUnrelatedProcessRunning()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var environment = new SetupTestEnvironment();
        using var unrelated = StartLoopbackProcess(environment.Root, "other-process.exe");
        try
        {
            using var blocker = StartLoopbackProcess(environment.Root, "codex.exe");
            try
            {
                var checker = new CodexProcessChecker(() => blocker.HasExited ? [] : [new("codex", true)], windows: true);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                await WindowsCodexProcessCloser.CloseAsync(checker, timeout.Token, () =>
                    blocker.HasExited ? [Process.GetProcessById(unrelated.Id)] :
                        [Process.GetProcessById(blocker.Id), Process.GetProcessById(unrelated.Id)]);

                Assert.True(blocker.HasExited);
                Assert.False(unrelated.HasExited);
            }
            finally
            {
                StopTestProcess(blocker);
            }
        }
        finally
        {
            StopTestProcess(unrelated);
        }
    }

    private static Process StartLoopbackProcess(string directory, string name)
    {
        var executable = Path.Combine(directory, name);
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), executable);
        return Process.Start(new ProcessStartInfo(executable, "-t 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!;
    }

    private static void StopTestProcess(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill();
            process.WaitForExit(3000);
        }
    }
}
