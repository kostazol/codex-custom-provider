using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using OpencodeEtProxy.Storage;

namespace LunaDesktopSetup.Core;

public sealed class ProviderLimitsTraySession : IAsyncDisposable
{
    private const string Ownership = "Custom Provider Limits tray instance v1";
    private readonly FileStream instanceLock;
    private readonly string pipeName;
    private readonly Action<string> handleCommand;
    private readonly CancellationTokenSource cancellation = new();
    private readonly Task listener;
    private int disposed;

    private ProviderLimitsTraySession(FileStream instanceLock, string pipeName, Action<string> handleCommand)
    {
        this.instanceLock = instanceLock;
        this.pipeName = pipeName;
        this.handleCommand = handleCommand;
        listener = ListenAsync();
    }

    public static ProviderLimitsTraySession? TryStart(DesktopSetupPaths paths, Action<string> handleCommand)
    {
        LunaPrivateProfile.RejectLinks(paths.WorkingDirectory);
        Directory.CreateDirectory(paths.WorkingDirectory);
        FileStream setupLock;
        try
        {
            setupLock = new FileStream(Path.Combine(paths.WorkingDirectory, "setup.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            throw new DesktopSetupException("Дождитесь завершения настройки и повторите запуск индикатора в трее.");
        }

        using (setupLock)
        {
            var journal = new DesktopLifecycleJournal(paths);
            if (journal.Exists && journal.Read().Action is DesktopLifecycleAction.FullCleanup or DesktopLifecycleAction.LegacyReset)
            {
                throw new DesktopSetupException("Завершите полную очистку перед запуском индикатора в трее.");
            }

            var instancePath = InstancePath(paths);
            LunaPrivateProfile.RejectLinks(instancePath);
            new SecureStorage().EnsureProtectedDirectory(Path.GetDirectoryName(instancePath)!);
            FileStream? instance = null;
            try
            {
                instance = new FileStream(instancePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                ValidateOwnership(instance);
                instance.Position = 0;
                instance.Write(Encoding.UTF8.GetBytes(Ownership));
                instance.Flush(true);
                return new ProviderLimitsTraySession(instance, PipeName(paths), handleCommand);
            }
            catch (IOException)
            {
                instance?.Dispose();
                return null;
            }
            catch
            {
                instance?.Dispose();
                throw;
            }
        }
    }

    public static bool IsRunning(DesktopSetupPaths paths)
    {
        var instancePath = InstancePath(paths);
        LunaPrivateProfile.RejectLinks(instancePath);
        if (!File.Exists(instancePath))
        {
            return false;
        }

        try
        {
            using var instance = new FileStream(instancePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    public static Task<bool> RefreshExistingAsync(DesktopSetupPaths paths, CancellationToken cancellationToken)
    {
        return SendAsync(paths, "refresh", cancellationToken);
    }

    public static async Task StopAsync(DesktopSetupPaths paths, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (!IsRunning(paths))
            {
                return;
            }

            await SendAsync(paths, "stop", cancellationToken);
            await Task.Delay(100, cancellationToken);
        }

        if (IsRunning(paths))
        {
            throw new DesktopSetupException("Не удалось закрыть индикатор в трее. Повторите полную очистку.");
        }
    }

    public static async Task StopAndRemoveAsync(DesktopSetupPaths paths, CancellationToken cancellationToken)
    {
        await StopAsync(paths, cancellationToken);
        var instancePath = InstancePath(paths);
        LunaPrivateProfile.RejectLinks(instancePath);
        if (File.Exists(instancePath))
        {
            using (var instance = new FileStream(instancePath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                ValidateOwnership(instance);
            }

            File.Delete(instancePath);
        }

        var directory = Path.GetDirectoryName(instancePath)!;
        if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
        {
            Directory.Delete(directory);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        await cancellation.CancelAsync();
        try
        {
            await listener;
        }
        finally
        {
            instanceLock.Dispose();
            cancellation.Dispose();
        }
    }

    private async Task ListenAsync()
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                try
                {
                    await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(cancellation.Token);
                    using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true);
                    using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
                    var command = await reader.ReadLineAsync(cancellation.Token);
                    var accepted = command is "refresh" or "stop";
                    await writer.WriteLineAsync((accepted ? "ok" : "unknown").AsMemory(), cancellation.Token);
                    if (accepted)
                    {
                        handleCommand(command!);
                    }
                }
                catch (IOException) when (!cancellation.IsCancellationRequested)
                {
                    await Task.Delay(100, cancellation.Token);
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (IOException) when (cancellation.IsCancellationRequested)
        {
        }
    }

    private static async Task<bool> SendAsync(DesktopSetupPaths paths, string command, CancellationToken cancellationToken)
    {
        if (!IsRunning(paths))
        {
            return false;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(600));
        try
        {
            await using var pipe = new NamedPipeClientStream(".", PipeName(paths), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(timeout.Token);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true);
            await writer.WriteLineAsync(command.AsMemory(), timeout.Token);
            return await reader.ReadLineAsync(timeout.Token) == "ok";
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static string InstancePath(DesktopSetupPaths paths)
    {
        return Path.Combine(paths.WorkingDirectory, "tray", "instance.lock");
    }

    private static string PipeName(DesktopSetupPaths paths)
    {
        var identity = Path.GetFullPath(paths.WorkingDirectory).ToUpperInvariant();
        return "CustomProviderLimitsTray-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..24];
    }

    private static void ValidateOwnership(FileStream instance)
    {
        if (instance.Length == 0)
        {
            return;
        }

        using var reader = new StreamReader(instance, Encoding.UTF8, false, 1024, true);
        if (instance.Length > 100 || reader.ReadToEnd() != Ownership)
        {
            throw new DesktopSetupException("Служебные данные индикатора изменены вручную. Обратитесь за помощью перед повторной настройкой.");
        }
    }
}
