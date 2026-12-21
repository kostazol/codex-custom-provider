using System.IO;
using System.Reflection;
using System.Net.Http;
using System.Windows;
using LunaDesktopSetup.Core;
using OpencodeEtProxy;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.CodexLb;

namespace LunaDesktopSetup;

public partial class App : System.Windows.Application
{
    private ProviderLimitsTraySession? traySession;
    private ProviderLimitsTrayHost? trayHost;
    private HttpClient? trayHttpClient;
    private bool stoppingTray;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--limits-tray"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                var paths = DesktopSetupPaths.FromCurrentUser();
                if (await ProviderLimitsTraySession.RefreshExistingAsync(paths, CancellationToken.None))
                {
                    Shutdown();
                    return;
                }

                traySession = ProviderLimitsTraySession.TryStart(paths, command =>
                {
                    _ = Dispatcher.InvokeAsync(async () =>
                    {
                        if (command == "stop")
                        {
                            await StopTrayAsync();
                        }
                        else if (trayHost is not null)
                        {
                            await trayHost.RefreshAsync();
                        }
                    });
                });
                if (traySession is null)
                {
                    await ProviderLimitsTraySession.RefreshExistingAsync(paths, CancellationToken.None);
                    Shutdown();
                    return;
                }

                trayHttpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                var reader = new LunaUsageReader(new CodexLbClient(trayHttpClient), AppContext.BaseDirectory, Environment.GetEnvironmentVariable);
                trayHost = new ProviderLimitsTrayHost(token =>
                {
                    var fallback = CodexCredentialResolver.ReadSavedEndpoint(paths.CodexHome)?.AbsoluteUri;
                    return reader.ReadAsync(fallback, token);
                }, ProviderLimitsTrayLauncher.OpenSetup, message => MessageBox.Show(message, CustomProviderLimits.DisplayName, MessageBoxButton.OK, MessageBoxImage.Information), TimeSpan.FromMinutes(1));
                trayHost.ExitRequested += async (_, _) => await StopTrayAsync();
                trayHost.Start();
            }
            catch
            {
                MessageBox.Show("Не удалось запустить индикатор лимитов в трее. Повторите запуск из окна настройки.", CustomProviderLimits.DisplayName, MessageBoxButton.OK, MessageBoxImage.Warning);
                await StopTrayAsync();
            }

            return;
        }

        var desktopSetupService = DesktopSetupService.Create(OpenPayload);
        var traySetup = await desktopSetupService.RememberSetupForTrayAsync(CancellationToken.None);
        var window = new MainWindow(desktopSetupService);
        MainWindow = window;
        window.Show();
        if (traySetup is { Success: false })
        {
            window.ShowStatus("Не удалось сохранить новую версию настроек для меню индикатора. " + traySetup.Message, false, traySetup.DiagnosticReport);
        }
    }

    private async Task StopTrayAsync()
    {
        if (stoppingTray)
        {
            return;
        }

        stoppingTray = true;
        try
        {
            if (trayHost is not null)
            {
                await trayHost.DisposeAsync();
            }
        }
        finally
        {
            if (traySession is not null)
            {
                await traySession.DisposeAsync();
            }

            trayHttpClient?.Dispose();
            Shutdown();
        }
    }

    private static Stream OpenPayload()
    {
        return Assembly.GetExecutingAssembly().GetManifestResourceStream("LunaDesktopSetup.Payload.zip") ?? throw new InvalidOperationException("Установочный пакет не найден. Откройте полный файл CodexCustomProvider.exe из выпуска приложения.");
    }
}
