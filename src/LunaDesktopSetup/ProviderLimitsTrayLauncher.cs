using System.Diagnostics;
using System.IO;
using LunaDesktopSetup.Core;

namespace LunaDesktopSetup;

public static class ProviderLimitsTrayLauncher
{
    public static async Task StartAsync(CancellationToken cancellationToken)
    {
        var paths = DesktopSetupPaths.FromCurrentUser();
        if (await ProviderLimitsTraySession.RefreshExistingAsync(paths, cancellationToken))
        {
            return;
        }

        using var process = StartProcess(ProviderLimitsTrayInstallation.InstalledExecutable(paths), ["--limits-tray"]);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await ProviderLimitsTraySession.RefreshExistingAsync(paths, cancellationToken))
            {
                return;
            }

            if (process.HasExited && process.ExitCode != 0)
            {
                break;
            }

            await Task.Delay(150, cancellationToken);
        }

        throw new InvalidOperationException("Не удалось запустить индикатор лимитов в трее. Повторите запуск.");
    }

    public static void OpenSetup()
    {
        var paths = DesktopSetupPaths.FromCurrentUser();
        using var process = StartProcess(ProviderLimitsTrayInstallation.InstalledSetupExecutable(paths), []);
    }

    private static Process StartProcess(string executable, string[] arguments)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, typeof(App).Assembly.GetName().Name + ".dll"));
        }

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить приложение настройки.");
    }
}
