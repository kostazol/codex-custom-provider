using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpencodeEtProxy.Codex;

namespace LunaDesktopSetup.Core;

internal static class WindowsCodexProcessCloser
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private static readonly TimeSpan GracePeriod = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    public static async Task CloseAsync(ICodexProcessChecker processChecker, CancellationToken cancellationToken, Func<Process[]>? enumerate = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }

        enumerate ??= Process.GetProcesses;
        using var currentProcess = Process.GetCurrentProcess();
        var sessionId = currentProcess.SessionId;
        var elapsed = Stopwatch.StartNew();
        var lastFailure = RequestExit(enumerate(), sessionId, force: false, cancellationToken);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                processChecker.EnsureStopped();
                return;
            }
            catch (CodexProcessException error)
            {
                if (elapsed.Elapsed >= ShutdownTimeout)
                {
                    throw new DesktopSetupException("Не удалось закрыть все процессы ChatGPT Desktop и Codex. Начатое действие остановлено.", lastFailure ?? error);
                }
            }

            if (elapsed.Elapsed >= GracePeriod)
            {
                lastFailure = RequestExit(enumerate(), sessionId, force: true, cancellationToken) ?? lastFailure;
            }

            await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private static Exception? RequestExit(Process[] processes, int sessionId, bool force, CancellationToken cancellationToken)
    {
        Exception? failure = null;
        try
        {
            foreach (var process in processes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (process.Id == Environment.ProcessId || !CodexProcessChecker.IsWindowsClientProcess(process.ProcessName) || process.SessionId != sessionId)
                    {
                        continue;
                    }

                    // Hold a handle while checking the live PID so an unrelated replacement cannot be closed.
                    using var handle = OpenProcess(ProcessQueryLimitedInformation, false, process.Id);
                    if (handle.IsInvalid)
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    }

                    using var identity = Process.GetProcessById(process.Id);
                    if (identity.SessionId != sessionId || !CodexProcessChecker.IsWindowsClientProcess(identity.ProcessName) || process.HasExited)
                    {
                        continue;
                    }

                    if (force)
                    {
                        process.Kill();
                    }
                    else
                    {
                        process.CloseMainWindow();
                    }
                }
                catch (ArgumentException)
                {
                    // The process exited before GetProcessById could read it.
                }
                catch (Win32Exception error)
                {
                    failure = error;
                }
                catch (InvalidOperationException error)
                {
                    failure ??= error;
                }
            }
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }

        return failure;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);
}
