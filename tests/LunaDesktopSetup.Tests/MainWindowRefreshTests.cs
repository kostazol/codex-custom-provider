using System.Runtime.ExceptionServices;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LunaDesktopSetup.Core;
using LunaDesktopSetup.Core.Tests;

namespace LunaDesktopSetup.Tests;

public sealed class MainWindowRefreshTests
{
    [Theory]
    [InlineData(false, "Устанавливаем плагин лимитов…")]
    [InlineData(true, "Обновляем плагин лимитов…")]
    public void PluginActivity_IdentifiesInstallAndUpdate(bool installed, string expectedMessage)
    {
        RunOnDispatcher(async () =>
        {
            using var environment = new SetupTestEnvironment();
            environment.WritePrivateProfile("https://provider.example.test", "synthetic-key");
            if (installed)
            {
                Directory.CreateDirectory(environment.Paths.CodexHome);
                var marketplace = environment.WriteMarketplaceRegistration(false, true);
                const string manifest = "{\"name\":\"custom-provider-limits\",\"version\":\"0.1.4\"}";
                File.WriteAllText(Path.Combine(marketplace, "plugins", "custom-provider-limits", "plugin.json"), manifest);
                var cache = Path.Combine(environment.Paths.CodexHome, "plugins", "cache", "custom-provider-local", "custom-provider-limits", "0.1.4");
                Directory.CreateDirectory(cache);
                File.WriteAllText(Path.Combine(cache, "plugin.json"), manifest);
            }

            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var window = new MainWindow(environment.CreateService(), _ => Task.CompletedTask)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false,
                ShowInTaskbar = false,
                Left = -10000,
                Top = -10000
            };
            using var messageBoxProbe = new NativeMessageBoxProbe(window);
            try
            {
                window.Show();
                await WaitUntilAsync(() => ((Button)window.FindName("VerifyButton")).IsEnabled);
                environment.DesktopLocator.Locate = async token =>
                {
                    await release.Task.WaitAsync(token);
                    return environment.DesktopLocator.Installation;
                };
                var button = (Button)window.FindName("InstallPluginButton");
                Assert.True(button.IsEnabled);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(expectedMessage, ((TextBlock)window.FindName("OperationStatus")).Text);
                Assert.Equal(Visibility.Visible, ((ProgressBar)window.FindName("OperationProgress")).Visibility);
                window.Close();
                Assert.True(window.IsVisible);
                Assert.Equal(expectedMessage, ((TextBlock)window.FindName("OperationStatus")).Text);
                environment.DesktopLocator.Locate = null;
                release.SetResult();
                await WaitUntilAsync(() => ((Button)window.FindName("VerifyButton")).IsEnabled);
                messageBoxProbe.AssertHealthy();
                Assert.Single(messageBoxProbe.Dialogs);
            }
            finally
            {
                environment.DesktopLocator.Locate = null;
                release.TrySetResult();
                await WaitUntilAsync(() => ((Button)window.FindName("VerifyButton")).IsEnabled);
                window.Close();
            }
        });
    }

    [Fact]
    public void Detection_ReflectsAutostartChangesThroughReadOnlyControls()
    {
        RunOnDispatcher(async () =>
        {
            using var environment = new SetupTestEnvironment();
            environment.WritePrivateProfile("https://provider.example.test", "synthetic-key");
            var service = environment.CreateService();
            Assert.True((await service.InstallTrayAsync(true, CancellationToken.None)).Success);
            var initialWrites = environment.TrayStartup.Writes;
            var window = new MainWindow(service, _ => Task.CompletedTask)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false,
                ShowInTaskbar = false,
                Left = -10000,
                Top = -10000
            };
            try
            {
                window.Show();
                await WaitUntilAsync(() => ((Button)window.FindName("VerifyButton")).IsEnabled);
                Assert.True(((CheckBox)window.FindName("TrayAutoStartOption")).IsChecked);
                Assert.NotEqual(Visibility.Visible, ((ProgressBar)window.FindName("OperationProgress")).Visibility);
                Assert.Equal(initialWrites, environment.TrayStartup.Writes);
                environment.TrayStartup.Command = null;
                NotifyActivated(window);
                await WaitUntilAsync(() => ((CheckBox)window.FindName("TrayAutoStartOption")).IsChecked == false);
                Assert.Equal(initialWrites, environment.TrayStartup.Writes);
                Assert.Null(environment.TrayStartup.Command);
                Assert.NotEqual(Visibility.Visible, ((ProgressBar)window.FindName("OperationProgress")).Visibility);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ActivationRefresh_AllowsFirstClickTrayLaunchAndDiscardsLateDetection()
    {
        RunOnDispatcher(async () =>
        {
            using var environment = new SetupTestEnvironment();
            environment.WritePrivateProfile("https://provider.example.test", "synthetic-key");
            var service = environment.CreateService();
            Assert.True((await service.InstallTrayAsync(false, CancellationToken.None)).Success);
            var releaseDetection = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var detectionCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var launchRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var completionDetectionRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var starts = 0;
            var detectionCalls = 0;
            ProviderLimitsTraySession? traySession = null;
            var window = new MainWindow(service, async token =>
            {
                starts++;
                await launchRelease.Task.WaitAsync(token);
                traySession = ProviderLimitsTraySession.TryStart(environment.Paths, _ => { });
                Assert.NotNull(traySession);
            })
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false,
                ShowInTaskbar = false,
                Left = -10000,
                Top = -10000
            };
            try
            {
                window.Show();
                await WaitUntilAsync(() => ((Button)window.FindName("VerifyButton")).IsEnabled);
                var retained = Directory.GetFiles(environment.Paths.PrivateProfileHome).ToDictionary(path => path, File.ReadAllBytes);
                ((TextBox)window.FindName("ServerAddress")).Text = "https://draft.example.test";
                await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ContextIdle);
                var idleHeight = window.ActualHeight;
                var cleanupY = ((Button)window.FindName("ResetSettingsButton")).TranslatePoint(new Point(0, 0), window).Y;
                var progress = (ProgressBar)window.FindName("OperationProgress");
                Assert.NotEqual(Visibility.Visible, progress.Visibility);
                environment.DesktopLocator.Locate = async token =>
                {
                    detectionCalls++;
                    using var registration = token.Register(() => detectionCancelled.TrySetResult());
                    await releaseDetection.Task;
                    return environment.DesktopLocator.Installation! with { Version = "STALE" };
                };
                NotifyActivated(window);
                NotifyActivated(window);
                Assert.Equal(1, detectionCalls);
                Assert.Equal("Проверяем состояние ChatGPT Desktop…", ((TextBlock)window.FindName("OperationStatus")).Text);
                Assert.NotEqual(Visibility.Visible, progress.Visibility);
                await AssertStableGeometryAsync(window, idleHeight, cleanupY);
                var startButton = (Button)window.FindName("StartTrayButton");
                Assert.True(startButton.IsEnabled, "Activation detection must keep the launch control available.");
                startButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, starts);
                Assert.Equal("Запускаем индикатор лимитов…", ((TextBlock)window.FindName("OperationStatus")).Text);
                Assert.Equal(Visibility.Visible, ((ProgressBar)window.FindName("OperationProgress")).Visibility);
                await AssertStableGeometryAsync(window, idleHeight, cleanupY);
                var progressOrigin = progress.TranslatePoint(new Point(0, 0), window);
                var cleanupButton = (Button)window.FindName("ResetSettingsButton");
                var cleanupOrigin = cleanupButton.TranslatePoint(new Point(0, 0), window);
                var description = (TextBlock)window.FindName("OperationStatus");
                var descriptionOrigin = description.TranslatePoint(new Point(0, 0), window);
                Assert.True(progressOrigin.X + progress.ActualWidth <= cleanupOrigin.X);
                Assert.True(progressOrigin.Y >= descriptionOrigin.Y + description.ActualHeight + 7.5);
                Assert.True(progressOrigin.Y + progress.ActualHeight <= cleanupOrigin.Y + cleanupButton.ActualHeight + 0.5);
                Assert.Equal(description.Text, description.ToolTip);
                await detectionCancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
                environment.DesktopLocator.Locate = async token =>
                {
                    await completionDetectionRelease.Task.WaitAsync(token);
                    return environment.DesktopLocator.Installation;
                };
                launchRelease.SetResult();
                await WaitUntilAsync(() => description.Text == "Проверяем состояние ChatGPT Desktop…");
                Assert.Equal(Visibility.Visible, progress.Visibility);
                await AssertStableGeometryAsync(window, idleHeight, cleanupY);
                environment.DesktopLocator.Locate = null;
                completionDetectionRelease.SetResult();
                await WaitUntilAsync(() => ((Button)window.FindName("VerifyButton")).IsEnabled);
                Assert.Equal("Установлен, запущен", ((TextBlock)window.FindName("TrayStatus")).Text);
                Assert.False(startButton.IsEnabled);
                Assert.Equal("Индикатор уже запущен.", startButton.ToolTip);
                Assert.NotEqual(Visibility.Visible, progress.Visibility);
                await AssertStableGeometryAsync(window, idleHeight, cleanupY);
                releaseDetection.SetResult();
                await Task.Delay(100);
                Assert.DoesNotContain("STALE", ((TextBlock)window.FindName("DesktopStatus")).Text);
                Assert.Equal("https://draft.example.test", ((TextBox)window.FindName("ServerAddress")).Text);
                Assert.Equal(1, starts);
                Assert.NotEqual(Visibility.Visible, progress.Visibility);
                await AssertStableGeometryAsync(window, idleHeight, cleanupY);
                Assert.All(retained, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
                await traySession!.DisposeAsync();
                traySession = null;
                NotifyActivated(window);
                await WaitUntilAsync(() => startButton.IsEnabled);
                Assert.Equal("Установлен, остановлен", ((TextBlock)window.FindName("TrayStatus")).Text);
            }
            finally
            {
                environment.DesktopLocator.Locate = null;
                releaseDetection.TrySetResult();
                launchRelease.TrySetResult();
                completionDetectionRelease.TrySetResult();
                await WaitUntilAsync(() => ((Button)window.FindName("VerifyButton")).IsEnabled);
                window.Close();
                if (traySession is not null)
                {
                    await traySession.DisposeAsync();
                }
            }
        });

        static async Task AssertStableGeometryAsync(MainWindow window, double expectedHeight, double cleanupY)
        {
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ContextIdle);
            Assert.InRange(window.ActualHeight, expectedHeight - 0.5, expectedHeight + 0.5);
            var currentCleanupY = ((Button)window.FindName("ResetSettingsButton")).TranslatePoint(new Point(0, 0), window).Y;
            Assert.InRange(currentCleanupY, cleanupY - 0.5, cleanupY + 0.5);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Close_CancelsInitialOrActivationDetectionDirectly(bool initialDetection)
    {
        RunOnDispatcher(async () =>
        {
            using var environment = new SetupTestEnvironment();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var closed = false;
            var window = new MainWindow(environment.CreateService(), _ => Task.CompletedTask)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false,
                ShowInTaskbar = false,
                Left = -10000,
                Top = -10000
            };
            window.Closed += (_, _) => closed = true;
            try
            {
                if (!initialDetection)
                {
                    window.Show();
                    await WaitUntilAsync(() => ((Button)window.FindName("VerifyButton")).IsEnabled);
                }

                environment.DesktopLocator.Locate = async token =>
                {
                    using var registration = token.Register(() => cancelled.TrySetResult());
                    entered.TrySetResult();
                    await release.Task;
                    return environment.DesktopLocator.Installation;
                };
                if (initialDetection)
                {
                    window.Show();
                }
                else
                {
                    NotifyActivated(window);
                }

                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                window.Close();
                Assert.True(closed);
                await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
                release.SetResult();
                await Task.Delay(100);
            }
            finally
            {
                release.TrySetResult();
                if (!closed)
                {
                    await WaitUntilAsync(() => ((Button)window.FindName("VerifyButton")).IsEnabled);
                    window.Close();
                }
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DiagnosticDialog_CopiesDisplayedReport(bool clipboardBusy)
    {
        RunOnDispatcher(() =>
        {
            const string report = "Operation: InstallProvider\r\nStage: InstallPlugin\r\nWin32 code: 5";
            var copied = new List<string>();
            var dialog = new SetupErrorDialog("Настройки провайдера сохранены.", report, text =>
            {
                if (clipboardBusy && copied.Count == 0)
                {
                    copied.Add(string.Empty);
                    throw new System.Runtime.InteropServices.ExternalException();
                }

                copied.Add(text);
            });
            var reportBox = (TextBox)dialog.FindName("Report");
            var copy = (Button)dialog.FindName("CopyButton");
            var status = (TextBlock)dialog.FindName("CopyStatus");

            Assert.True(reportBox.IsReadOnly);
            Assert.Equal(report, reportBox.Text);
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (clipboardBusy)
            {
                Assert.Contains("Буфер обмена занят", status.Text);
                copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }

            Assert.Equal(report, copied.Last());
            Assert.Equal("Скопировано", status.Text);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void ModelCatalogUpgrade_UsesSavedProviderAndDoesNotInstallThePlugin()
    {
        RunOnDispatcher(async () =>
        {
            using var environment = new SetupTestEnvironment();
            environment.WriteProvider("https://provider.example.test", "synthetic-key");
            var window = new MainWindow(environment.CreateService(), _ => Task.CompletedTask)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false,
                ShowInTaskbar = false,
                Left = -10000,
                Top = -10000
            };
            using var messageBoxProbe = new NativeMessageBoxProbe(window);
            try
            {
                window.Show();
                var update = (Button)window.FindName("UpdateModelCatalogButton");
                await WaitUntilAsync(() => update.IsVisible && update.IsEnabled);
                window.UpdateLayout();
                Assert.Equal("Обновить каталог моделей", update.Content);
                var verify = (Button)window.FindName("VerifyButton");
                var toggle = (Button)window.FindName("ToggleProviderButton");
                var apply = (Button)window.FindName("ApplyButton");
                Assert.Equal(verify.TranslatePoint(new Point(), window).X, toggle.TranslatePoint(new Point(), window).X, 2);
                Assert.Equal(apply.TranslatePoint(new Point(), window).X, update.TranslatePoint(new Point(), window).X, 2);
                Assert.Equal(verify.ActualWidth, toggle.ActualWidth, 2);
                Assert.Equal(apply.ActualWidth, update.ActualWidth, 2);
                Assert.Equal(toggle.TranslatePoint(new Point(), window).Y, update.TranslatePoint(new Point(), window).Y, 2);
                Assert.Equal(false, ((CheckBox)window.FindName("InstallPluginOption")).IsChecked);
                update.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitUntilAsync(() => update.Visibility == Visibility.Collapsed);
                Assert.Contains("Каталог моделей настроен", ((TextBlock)window.FindName("OperationStatus")).Text);
                Assert.Empty(messageBoxProbe.Dialogs);
                Assert.Empty(environment.ProcessRunner.Calls);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ExistingProviderCanEnableStatusAfterCheckingTheSavedKey()
    {
        RunOnDispatcher(async () =>
        {
            using var environment = new SetupTestEnvironment();
            environment.WriteProvider("https://provider.example.test", "synthetic-key");
            environment.HttpHandler.UsageResponse = """{"limits":[{"limit_type":"cost_usd","source":"api_key_limit","limit_window":"monthly"}]}""";
            environment.HttpHandler.NativeResponse = """{"reached":false,"usage_periods":[{"period":"month","period_start":1,"period_end":2,"current_usage_amount":{"amount":"4.00","unit":"usd"},"effective_usage_limit":{"amount":"20.00","unit":"usd"}}]}""";
            var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
            var keyPath = Path.Combine(environment.Paths.CodexHome, ".env");
            var before = File.ReadAllLines(configPath);
            var key = File.ReadAllBytes(keyPath);
            var window = new MainWindow(environment.CreateService(), _ => Task.CompletedTask)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false,
                Left = -10000, Top = -10000
            };
            using var messageBoxProbe = new NativeMessageBoxProbe(window);
            try
            {
                window.Show();
                var apply = (Button)window.FindName("ApplyButton");
                var verify = (Button)window.FindName("VerifyButton");
                await WaitUntilAsync(() => verify.IsEnabled);
                Assert.False(apply.IsEnabled);
                verify.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitUntilAsync(() => apply.IsEnabled);
                Assert.Equal("Включить лимит в /status", apply.Content);
                Assert.Equal(before, File.ReadAllLines(configPath));
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitUntilAsync(() => verify.IsEnabled && !apply.IsEnabled);
                var after = File.ReadAllLines(configPath);
                Assert.Contains("usage_url = \"https://provider.example.test/v1/usage/me?display=percent\"", after);
                Assert.Equal(before, after.Where(line => !line.StartsWith("usage_url", StringComparison.Ordinal)));
                Assert.Equal(key, File.ReadAllBytes(keyPath));
                Assert.Empty(environment.ProcessRunner.Calls);
                Assert.Empty(messageBoxProbe.Dialogs);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void NotifyActivated(MainWindow window)
    {
        typeof(Window).GetMethod("OnActivated", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [EventArgs.Empty]);
    }

    private static void RunOnDispatcher(Func<Task> exercise)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            _ = Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await exercise();
                }
                catch (Exception error)
                {
                    failure = error;
                }
                finally
                {
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "The isolated refresh flow did not finish.");
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The isolated setup flow did not reach its expected state.");
            await Task.Delay(1);
        }
    }
}
