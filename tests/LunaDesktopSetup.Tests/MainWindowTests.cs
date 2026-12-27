using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LunaDesktopSetup.Core;
using LunaDesktopSetup.Core.Tests;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.Processes;
using Tomlyn;
using Tomlyn.Model;

namespace LunaDesktopSetup.Tests;

public sealed class MainWindowTests
{
    private const string CloseConfirmation = "Закрыть ChatGPT Desktop и процессы Codex в этом сеансе Windows, чтобы продолжить?\n\nЕсли они не закроются сами, утилита завершит их принудительно. Текущая работа в этих приложениях может прерваться.";

    [Fact]
    public void WindowSupportsDetectionDirtyStateCancellationProviderSaveAndResetThroughItsControls()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try
            {
                ExerciseWindow();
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
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(45)), "The setup window did not finish its isolated UI flow.");
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private static void ExerciseWindow()
    {
        const string presetServerAddress = "https://provider.example";
        using var environment = new SetupTestEnvironment();
        File.WriteAllText(Path.Combine(environment.Root, "connection.json"), $$"""{"baseUrl":"{{presetServerAddress}}"}""");
        var messageBoxProbes = new List<NativeMessageBoxProbe>();
        var trayStarts = 0;
        var window = OpenWindow();
        try
        {
            Assert.Equal("CodexCustomProvider", window.Title);
            Assert.Equal("Пользовательский провайдер (не установлен)", Control<TextBlock>(window, "ProviderHeading").Text);
            Assert.False(Control<Button>(window, "ResetSettingsButton").IsEnabled);
            Assert.Equal(Visibility.Collapsed, Control<Button>(window, "ResetSettingsButton").Visibility);
            Assert.True(Control<Border>(window, "ActionsFooter").ActualHeight >= 40);
            Assert.Equal(Visibility.Hidden, Control<ProgressBar>(window, "OperationProgress").Visibility);
            Assert.Equal("Полная очистка и выход", Control<Button>(window, "ResetSettingsButton").Content);
            Assert.Equal("API-ключ ещё не сохранён", Control<TextBlock>(window, "KeyCredentialStatus").Text);
            Assert.False(Control<Button>(window, "StartTrayButton").IsEnabled);
            Assert.Equal(Visibility.Collapsed, Control<Button>(window, "StartTrayButton").Visibility);
            Assert.False(Control<CheckBox>(window, "InstallTrayOption").IsChecked);
            Assert.False(Control<CheckBox>(window, "TrayAutoStartOption").IsChecked);
            Assert.False(Control<Button>(window, "InstallTrayButton").IsEnabled);
            Assert.False(Control<Button>(window, "RemoveTrayButton").IsEnabled);
            Assert.Equal("Индикатор не установлен", Control<TextBlock>(window, "TrayStatus").Text);
            Assert.False(Control<Button>(window, "ToggleProviderButton").IsEnabled);
            Assert.Equal(Visibility.Collapsed, Control<Button>(window, "ToggleProviderButton").Visibility);
            Assert.Equal(Visibility.Collapsed, Control<Button>(window, "SaveKeyButton").Visibility);
            Assert.False(Control<Button>(window, "RemovePluginButton").IsEnabled);
            Assert.Equal("Плагин ещё не установлен", Control<TextBlock>(window, "PluginStatus").Text);
            Assert.Equal(string.Empty, Control<TextBlock>(window, "AvailablePluginVersion").Text);
            Assert.Equal(Visibility.Collapsed, Control<TextBlock>(window, "AvailablePluginVersion").Visibility);
            Assert.Equal("Установить плагин", Control<Button>(window, "InstallPluginButton").Content);
            Assert.True(Control<Button>(window, "InstallPluginButton").IsEnabled);
            Assert.Equal(presetServerAddress, Control<TextBox>(window, "ServerAddress").Text);
            Assert.Equal("Установить провайдера", Control<Button>(window, "ApplyButton").Content);
            Assert.True(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.False(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Assert.False(Control<CheckBox>(window, "InstallPluginOption").IsChecked);
            Assert.Equal(Visibility.Visible, Control<StackPanel>(window, "KeyEditor").Visibility);
            Assert.False(Directory.Exists(environment.Paths.CodexHome));
            Assert.Empty(environment.HttpHandler.Requests);
            Capture(window, "new-setup.png");

            Control<PasswordBox>(window, "ApiKeyInput").Password = "synthetic-discarded-initial-key";
            Assert.Equal(Visibility.Collapsed, Control<Button>(window, "SaveKeyButton").Visibility);
            Assert.True(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Click(window, "CancelChangesButton");
            Assert.Equal(string.Empty, Control<PasswordBox>(window, "ApiKeyInput").Password);
            Assert.Equal(presetServerAddress, Control<TextBox>(window, "ServerAddress").Text);
            Assert.Equal(Visibility.Visible, Control<StackPanel>(window, "KeyEditor").Visibility);
            Assert.Equal(Visibility.Collapsed, Control<DockPanel>(window, "SavedKeyRow").Visibility);
            Assert.False(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Assert.True(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.False(Directory.Exists(environment.Paths.CodexHome));
            Assert.Empty(environment.HttpHandler.Requests);

            VerifyInitialInstallThroughControls();

            window.Close();
            environment.WritePrivateProfile("https://previous.example.test", "synthetic-stored-key");
            window = OpenWindow();
            Assert.Equal("Пользовательский провайдер (не установлен)", Control<TextBlock>(window, "ProviderHeading").Text);
            Assert.True(Control<Button>(window, "InstallTrayButton").IsEnabled);
            Assert.False(Control<Button>(window, "StartTrayButton").IsEnabled);
            var trayRetainedFiles = Directory.GetFiles(environment.Paths.PrivateProfileHome).ToDictionary(path => path, File.ReadAllBytes);
            Control<TextBox>(window, "ServerAddress").Text = "https://tray-draft.example.test";
            environment.ProcessChecker.Running = true;
            Click(window, "InstallTrayButton");
            WaitUntil(window, () => trayStarts == 1 && Control<Button>(window, "VerifyButton").IsEnabled);
            Assert.Equal("https://tray-draft.example.test", Control<TextBox>(window, "ServerAddress").Text);
            Assert.All(trayRetainedFiles, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
            Assert.True(Control<Button>(window, "StartTrayButton").IsEnabled);
            Assert.False(Control<Button>(window, "InstallTrayButton").IsEnabled);
            Assert.Equal(Visibility.Collapsed, Control<Button>(window, "InstallTrayButton").Visibility);
            Assert.True(Control<Button>(window, "RemoveTrayButton").IsEnabled);
            Control<CheckBox>(window, "TrayAutoStartOption").IsChecked = true;
            WaitUntil(window, () => environment.TrayStartup.Command is not null && Control<Button>(window, "VerifyButton").IsEnabled);
            Assert.Contains("CodexCustomProvider.exe\" --limits-tray", environment.TrayStartup.Command);
            Assert.Equal("https://tray-draft.example.test", Control<TextBox>(window, "ServerAddress").Text);
            Click(window, "RemoveTrayButton");
            WaitUntil(window, () => Control<Button>(window, "InstallTrayButton").IsEnabled && Control<Button>(window, "VerifyButton").IsEnabled);
            Assert.Null(environment.TrayStartup.Command);
            Assert.False(Control<CheckBox>(window, "TrayAutoStartOption").IsChecked);
            Assert.False(Control<CheckBox>(window, "InstallTrayOption").IsChecked);
            Assert.All(trayRetainedFiles, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
            environment.ProcessChecker.Running = false;
            Control<TextBox>(window, "ServerAddress").Text = "https://previous.example.test";
            Assert.True(Control<Button>(window, "ResetSettingsButton").IsEnabled);
            Assert.Equal("https://previous.example.test", Control<TextBox>(window, "ServerAddress").Text);
            Assert.Equal("Установить провайдера", Control<Button>(window, "ApplyButton").Content);
            Assert.Equal(Visibility.Collapsed, Control<Button>(window, "SaveKeyButton").Visibility);
            Assert.Equal(Visibility.Collapsed, Control<Button>(window, "ToggleProviderButton").Visibility);
            Assert.True(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.False(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Assert.Equal(Visibility.Collapsed, Control<StackPanel>(window, "KeyEditor").Visibility);
            Click(window, "VerifyButton");
            WaitUntil(window, () => Control<Button>(window, "VerifyButton").IsEnabled && Control<TextBlock>(window, "OperationStatus").Text.Contains("Подключение проверено", StringComparison.Ordinal));
            Assert.Equal("synthetic-stored-key", environment.HttpHandler.Keys.Last());
            Assert.Equal("https://previous.example.test/backend-api/codex/models", environment.HttpHandler.Requests.Last().AbsoluteUri);
            Assert.Contains("GPT-6.3 Astra доступна", Control<TextBlock>(window, "OperationStatus").Text);
            Assert.False(Directory.Exists(environment.Paths.CodexHome));
            Assert.False(Control<Button>(window, "CancelChangesButton").IsEnabled);

            var privateConfigBeforeCancel = File.ReadAllBytes(Path.Combine(environment.Paths.PrivateProfileHome, "config.toml"));
            var privateKeyBeforeCancel = File.ReadAllBytes(Path.Combine(environment.Paths.PrivateProfileHome, ".env"));
            var requestsBeforePrivateCancel = environment.HttpHandler.Requests.Count;
            Control<TextBox>(window, "ServerAddress").Text = "https://discarded-private.example.test";
            Click(window, "ReplaceKeyButton");
            Assert.Equal(Visibility.Visible, Control<Button>(window, "SaveKeyButton").Visibility);
            Assert.False(Control<Button>(window, "SaveKeyButton").IsEnabled);
            Control<PasswordBox>(window, "ApiKeyInput").Password = "synthetic-discarded-private-key";
            Assert.True(Control<Button>(window, "SaveKeyButton").IsEnabled);
            Control<CheckBox>(window, "InstallPluginOption").IsChecked = true;
            Click(window, "CancelChangesButton");
            Assert.Equal("https://previous.example.test", Control<TextBox>(window, "ServerAddress").Text);
            Assert.Equal(string.Empty, Control<PasswordBox>(window, "ApiKeyInput").Password);
            Assert.Equal(Visibility.Collapsed, Control<StackPanel>(window, "KeyEditor").Visibility);
            Assert.Equal(Visibility.Visible, Control<DockPanel>(window, "SavedKeyRow").Visibility);
            Assert.Equal(Visibility.Collapsed, Control<Button>(window, "SaveKeyButton").Visibility);
            Assert.False(Control<CheckBox>(window, "InstallPluginOption").IsChecked);
            Assert.True(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.False(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Assert.Equal(requestsBeforePrivateCancel, environment.HttpHandler.Requests.Count);
            Assert.Equal(privateConfigBeforeCancel, File.ReadAllBytes(Path.Combine(environment.Paths.PrivateProfileHome, "config.toml")));
            Assert.Equal(privateKeyBeforeCancel, File.ReadAllBytes(Path.Combine(environment.Paths.PrivateProfileHome, ".env")));
            Assert.False(Directory.Exists(environment.Paths.CodexHome));
            Assert.Empty(environment.ProcessRunner.Calls);

            window.Close();
            environment.WriteProvider("https://previous.example.test", "synthetic-stored-key");
            var providerConfigPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
            var validProviderConfig = File.ReadAllBytes(providerConfigPath);
            File.WriteAllText(providerConfigPath, "broken = [\r\n");
            window = OpenWindow();
            Assert.StartsWith("Не удалось проверить настройки провайдера.", Control<TextBlock>(window, "ProviderStatus").Text);
            Assert.Equal("Пользовательский провайдер (статус неизвестен)", Control<TextBlock>(window, "ProviderHeading").Text);
            window.Close();
            File.WriteAllBytes(providerConfigPath, validProviderConfig);
            window = OpenWindow();
            Assert.Equal("Пользовательский провайдер (установлен)", Control<TextBlock>(window, "ProviderHeading").Text);
            Assert.Equal(Visibility.Visible, Control<Button>(window, "ToggleProviderButton").Visibility);
            Assert.Equal(Visibility.Collapsed, Control<Button>(window, "SaveKeyButton").Visibility);
            Assert.True(Control<Button>(window, "ResetSettingsButton").IsEnabled);
            Assert.Equal("https://previous.example.test", Control<TextBox>(window, "ServerAddress").Text);
            Assert.Contains("previous.example.test", Control<TextBlock>(window, "SavedAddress").Text);
            Assert.Equal(Visibility.Collapsed, Control<StackPanel>(window, "KeyEditor").Visibility);
            Assert.Equal("Сохранить изменения", Control<Button>(window, "ApplyButton").Content);
            Assert.False(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.Equal("Адрес сервера уже сохранён.", Control<Button>(window, "ApplyButton").ToolTip);
            Assert.True(ToolTipService.GetShowOnDisabled(Control<Button>(window, "ApplyButton")));
            Assert.False(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Capture(window, "provider-installed.png");

            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            var actionButtons = new[] { Control<Button>(window, "VerifyButton"), Control<Button>(window, "ApplyButton"), Control<Button>(window, "CancelChangesButton") };
            var actionGrid = Assert.IsType<Grid>(VisualTreeHelper.GetParent(actionButtons[0]));
            actionGrid.BringIntoView();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            window.UpdateLayout();
            var actionOrigin = actionGrid.TranslatePoint(new Point(0, 0), window);
            var actionRight = actionOrigin.X + actionGrid.ActualWidth;
            var actionTop = actionButtons[0].TranslatePoint(new Point(0, 0), window).Y;
            var scrollViewer = Assert.IsType<Grid>(window.Content).Children.OfType<ScrollViewer>().Single();
            var viewportBottom = scrollViewer.TranslatePoint(new Point(0, scrollViewer.ActualHeight), window).Y;
            Assert.InRange(actionRight, 0, window.ActualWidth);
            foreach (var button in actionButtons)
            {
                var origin = button.TranslatePoint(new Point(0, 0), window);
                Assert.Equal(actionTop, origin.Y, 3);
                Assert.True(button.ActualWidth > 0);
                Assert.InRange(origin.X, actionOrigin.X - 0.5, actionRight);
                Assert.InRange(origin.X + button.ActualWidth, origin.X, actionRight + 0.5);
                Assert.InRange(origin.Y + button.ActualHeight, origin.Y, viewportBottom + 0.5);
            }

            var resetButton = Control<Button>(window, "ResetSettingsButton");
            var resetOrigin = resetButton.TranslatePoint(new Point(0, 0), window);
            Assert.InRange(resetOrigin.X, 0, window.ActualWidth);
            Assert.InRange(resetOrigin.X + resetButton.ActualWidth, resetOrigin.X, window.ActualWidth);
            Assert.InRange(resetOrigin.Y, 0, window.ActualHeight);
            Assert.InRange(resetOrigin.Y + resetButton.ActualHeight, resetOrigin.Y, window.ActualHeight);

            Capture(window, "three-actions-930px.png");
            window.Width = 1080;
            window.Height = 780;
            window.UpdateLayout();

            Control<CheckBox>(window, "InstallPluginOption").IsChecked = true;
            Assert.False(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.True(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Click(window, "CancelChangesButton");
            Assert.False(Control<CheckBox>(window, "InstallPluginOption").IsChecked);
            Assert.False(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.False(Control<Button>(window, "CancelChangesButton").IsEnabled);

            var configurationPaths = new[]
            {
                Path.Combine(environment.Paths.CodexHome, "config.toml"),
                Path.Combine(environment.Paths.CodexHome, ".env"),
                Path.Combine(environment.Paths.PrivateProfileHome, "config.toml"),
                Path.Combine(environment.Paths.PrivateProfileHome, ".env")
            };
            var beforeCancel = configurationPaths.ToDictionary(path => path, File.ReadAllBytes);
            var requestsBeforeCancel = environment.HttpHandler.Requests.Count;
            var commandsBeforeCancel = environment.ProcessRunner.Calls.Count;
            Control<TextBox>(window, "ServerAddress").Text = "https://discarded.example.test";
            Assert.True(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.True(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Click(window, "ReplaceKeyButton");
            Control<PasswordBox>(window, "ApiKeyInput").Password = "synthetic-discarded-key";
            Control<CheckBox>(window, "InstallPluginOption").IsChecked = true;
            Click(window, "CancelChangesButton");
            Assert.Equal("https://previous.example.test", Control<TextBox>(window, "ServerAddress").Text);
            Assert.Equal(string.Empty, Control<PasswordBox>(window, "ApiKeyInput").Password);
            Assert.Equal(Visibility.Collapsed, Control<StackPanel>(window, "KeyEditor").Visibility);
            Assert.Equal(Visibility.Visible, Control<DockPanel>(window, "SavedKeyRow").Visibility);
            Assert.False(Control<CheckBox>(window, "InstallPluginOption").IsChecked);
            Assert.False(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.False(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Assert.Equal(requestsBeforeCancel, environment.HttpHandler.Requests.Count);
            Assert.Equal(commandsBeforeCancel, environment.ProcessRunner.Calls.Count);
            foreach (var entry in beforeCancel)
            {
                Assert.Equal(entry.Value, File.ReadAllBytes(entry.Key));
            }

            Control<TextBox>(window, "ServerAddress").Text = "https://changed.example.test";
            Control<CheckBox>(window, "InstallPluginOption").IsChecked = false;
            Assert.Equal("Сохранить изменения", Control<Button>(window, "ApplyButton").Content);
            Assert.True(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.True(Control<Button>(window, "CancelChangesButton").IsEnabled);
            var requestsBeforeVerification = environment.HttpHandler.Requests.Count;
            Click(window, "VerifyButton");
            WaitUntil(window, () => Control<Button>(window, "VerifyButton").IsEnabled && environment.HttpHandler.Requests.Count == requestsBeforeVerification + 2 && Control<TextBlock>(window, "OperationStatus").Text.Contains("Подключение проверено", StringComparison.Ordinal));
            Assert.Equal("https://changed.example.test", Control<TextBox>(window, "ServerAddress").Text);
            Assert.False(Control<CheckBox>(window, "InstallPluginOption").IsChecked);
            Assert.True(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.True(Control<Button>(window, "CancelChangesButton").IsEnabled);
            foreach (var entry in beforeCancel)
            {
                Assert.Equal(entry.Value, File.ReadAllBytes(entry.Key));
            }

            Capture(window, "provider-address-edited.png");
            Click(window, "ApplyButton");
            WaitUntil(window, () => Control<Button>(window, "VerifyButton").IsEnabled && Control<TextBlock>(window, "OperationStatus").Text.Contains("Настройки провайдера сохранены", StringComparison.Ordinal) && Control<TextBlock>(window, "SavedAddress").Text.Contains("changed.example.test", StringComparison.Ordinal));
            Assert.Equal("https://changed.example.test/backend-api/codex/models", environment.HttpHandler.Requests.Last().AbsoluteUri);
            Assert.Equal("synthetic-stored-key", environment.HttpHandler.Keys.Last());
            Assert.Contains("changed.example.test/backend-api/codex", File.ReadAllText(Path.Combine(environment.Paths.CodexHome, "config.toml")));
            Assert.Contains("https://changed.example.test", File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, "config.toml")));
            Assert.Equal("synthetic-stored-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, ".env"))));
            Assert.Equal("synthetic-stored-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, ".env"))));
            Assert.Equal("Сохранить изменения", Control<Button>(window, "ApplyButton").Content);
            Assert.False(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.False(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Assert.False(Control<CheckBox>(window, "InstallPluginOption").IsChecked);

            Control<CheckBox>(window, "InstallPluginOption").IsChecked = true;
            Control<TextBox>(window, "ServerAddress").Text = "https://discarded-after-save.example.test";
            Assert.True(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.True(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Click(window, "CancelChangesButton");
            Assert.Equal("https://changed.example.test", Control<TextBox>(window, "ServerAddress").Text);
            Assert.False(Control<CheckBox>(window, "InstallPluginOption").IsChecked);
            Assert.False(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.False(Control<Button>(window, "CancelChangesButton").IsEnabled);

            Click(window, "ReplaceKeyButton");
            Assert.Equal(Visibility.Visible, Control<StackPanel>(window, "KeyEditor").Visibility);
            Assert.Equal(Visibility.Visible, Control<Button>(window, "SaveKeyButton").Visibility);
            Assert.False(Control<Button>(window, "SaveKeyButton").IsEnabled);
            Assert.False(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.True(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Control<PasswordBox>(window, "ApiKeyInput").Password = "synthetic-unsaved-key-only-edit";
            Assert.True(Control<Button>(window, "SaveKeyButton").IsEnabled);
            Assert.False(Control<Button>(window, "ApplyButton").IsEnabled);
            Control<PasswordBox>(window, "ApiKeyInput").Password = string.Empty;
            Assert.False(Control<Button>(window, "SaveKeyButton").IsEnabled);
            var requestCount = environment.HttpHandler.Requests.Count;
            ClickForProblem("VerifyButton", "Введите ключ провайдера или выберите сохранённый ключ.");
            Assert.Equal(requestCount, environment.HttpHandler.Requests.Count);
            Assert.Equal(Visibility.Visible, Control<StackPanel>(window, "KeyEditor").Visibility);
            Assert.False(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.True(Control<Button>(window, "CancelChangesButton").IsEnabled);
            ClickForProblem("VerifyButton", "Введите ключ провайдера или выберите сохранённый ключ.");
            Assert.Equal(requestCount, environment.HttpHandler.Requests.Count);
            Assert.Equal(Visibility.Visible, Control<StackPanel>(window, "KeyEditor").Visibility);
            Assert.Equal("https://changed.example.test", Control<TextBox>(window, "ServerAddress").Text);
            Assert.False(Control<CheckBox>(window, "InstallPluginOption").IsChecked);
            Control<TextBox>(window, "ServerAddress").Text = presetServerAddress;
            Control<PasswordBox>(window, "ApiKeyInput").Password = "synthetic-replacement-key";
            Assert.True(Control<Button>(window, "SaveKeyButton").IsEnabled);
            var requestsBeforeReplacementVerification = environment.HttpHandler.Requests.Count;
            Click(window, "VerifyButton");
            WaitUntil(window, () => Control<Button>(window, "VerifyButton").IsEnabled && environment.HttpHandler.Requests.Count == requestsBeforeReplacementVerification + 2 && Control<TextBlock>(window, "OperationStatus").Text.Contains("Подключение проверено", StringComparison.Ordinal));
            Assert.Equal("synthetic-replacement-key", environment.HttpHandler.Keys.Last());
            Assert.Equal("synthetic-replacement-key", Control<PasswordBox>(window, "ApiKeyInput").Password);
            Assert.Equal(presetServerAddress, Control<TextBox>(window, "ServerAddress").Text);
            Assert.True(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.True(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Assert.Contains("changed.example.test", File.ReadAllText(Path.Combine(environment.Paths.CodexHome, "config.toml")));

            Control<CheckBox>(window, "InstallPluginOption").IsChecked = false;
            Click(window, "ApplyButton");
            WaitUntil(window, () => Control<Button>(window, "VerifyButton").IsEnabled && Control<TextBlock>(window, "OperationStatus").Text.Contains("Настройки провайдера сохранены", StringComparison.Ordinal) && Control<TextBlock>(window, "SavedAddress").Text.Contains("provider.example", StringComparison.Ordinal));
            var savedConfig = File.ReadAllText(Path.Combine(environment.Paths.CodexHome, "config.toml"));
            Assert.Contains("provider.example/backend-api/codex", savedConfig);
            Assert.Contains("custom-model", savedConfig);
            Assert.Contains("model_reasoning_effort = \"high\"", savedConfig);
            Assert.Empty(environment.ProcessRunner.Calls);
            Assert.Equal("synthetic-replacement-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, ".env"))));
            Assert.Equal("synthetic-replacement-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, ".env"))));
            Assert.Equal(string.Empty, Control<PasswordBox>(window, "ApiKeyInput").Password);
            Assert.Equal(Visibility.Collapsed, Control<StackPanel>(window, "KeyEditor").Visibility);
            Assert.Equal(Visibility.Collapsed, Control<Button>(window, "SaveKeyButton").Visibility);
            Assert.False(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.False(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Assert.False(Control<CheckBox>(window, "InstallPluginOption").IsChecked);
            Capture(window, "updated-setup.png");

            var providerConfigBeforePlugin = File.ReadAllBytes(Path.Combine(environment.Paths.CodexHome, "config.toml"));
            var providerKeyBeforePlugin = File.ReadAllBytes(Path.Combine(environment.Paths.CodexHome, ".env"));
            Control<TextBox>(window, "ServerAddress").Text = "https://plugin-draft.example.test";
            Click(window, "ReplaceKeyButton");
            Control<PasswordBox>(window, "ApiKeyInput").Password = "synthetic-plugin-draft-key";
            Control<CheckBox>(window, "InstallPluginOption").IsChecked = true;
            Click(window, "InstallPluginButton");
            WaitUntil(window, () => Control<Button>(window, "VerifyButton").IsEnabled && Control<TextBlock>(window, "OperationStatus").Text.Contains("Плагин лимитов установлен", StringComparison.Ordinal));
            Assert.Equal("https://plugin-draft.example.test", Control<TextBox>(window, "ServerAddress").Text);
            Assert.Equal("synthetic-plugin-draft-key", Control<PasswordBox>(window, "ApiKeyInput").Password);
            Assert.True(Control<CheckBox>(window, "InstallPluginOption").IsChecked);
            Assert.True(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.True(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Assert.Equal(providerConfigBeforePlugin, File.ReadAllBytes(Path.Combine(environment.Paths.CodexHome, "config.toml")));
            Assert.Equal(providerKeyBeforePlugin, File.ReadAllBytes(Path.Combine(environment.Paths.CodexHome, ".env")));
            Assert.Equal("https://plugin-draft.example.test/v1/usage", environment.HttpHandler.Requests.Last().AbsoluteUri);
            Assert.Equal("synthetic-plugin-draft-key", environment.HttpHandler.Keys.Last());
            Assert.Contains("https://plugin-draft.example.test", File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, "config.toml")));
            Assert.Equal("synthetic-plugin-draft-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, ".env"))));
            Assert.NotEmpty(environment.ProcessRunner.Calls);

            var privateConfigBeforePluginCancel = File.ReadAllBytes(Path.Combine(environment.Paths.PrivateProfileHome, "config.toml"));
            var privateKeyBeforePluginCancel = File.ReadAllBytes(Path.Combine(environment.Paths.PrivateProfileHome, ".env"));
            var requestsBeforePluginCancel = environment.HttpHandler.Requests.Count;
            var commandsBeforePluginCancel = environment.ProcessRunner.Calls.Count;
            Click(window, "CancelChangesButton");
            Assert.Equal(presetServerAddress, Control<TextBox>(window, "ServerAddress").Text);
            Assert.Equal(string.Empty, Control<PasswordBox>(window, "ApiKeyInput").Password);
            Assert.Equal(Visibility.Collapsed, Control<StackPanel>(window, "KeyEditor").Visibility);
            Assert.False(Control<CheckBox>(window, "InstallPluginOption").IsChecked);
            Assert.False(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.False(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Assert.Equal(requestsBeforePluginCancel, environment.HttpHandler.Requests.Count);
            Assert.Equal(commandsBeforePluginCancel, environment.ProcessRunner.Calls.Count);
            Assert.Equal(providerConfigBeforePlugin, File.ReadAllBytes(Path.Combine(environment.Paths.CodexHome, "config.toml")));
            Assert.Equal(providerKeyBeforePlugin, File.ReadAllBytes(Path.Combine(environment.Paths.CodexHome, ".env")));
            Assert.Equal(privateConfigBeforePluginCancel, File.ReadAllBytes(Path.Combine(environment.Paths.PrivateProfileHome, "config.toml")));
            Assert.Equal(privateKeyBeforePluginCancel, File.ReadAllBytes(Path.Combine(environment.Paths.PrivateProfileHome, ".env")));
            Click(window, "VerifyButton");
            WaitUntil(window, () => Control<Button>(window, "VerifyButton").IsEnabled && environment.HttpHandler.Requests.Count == requestsBeforePluginCancel + 2 && Control<TextBlock>(window, "OperationStatus").Text.Contains("Подключение проверено", StringComparison.Ordinal));
            Assert.Equal("synthetic-replacement-key", environment.HttpHandler.Keys.Last());
            Assert.Equal(presetServerAddress + "/backend-api/codex/models", environment.HttpHandler.Requests.Last().AbsoluteUri);
            Assert.False(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.False(Control<Button>(window, "CancelChangesButton").IsEnabled);

            window.Close();
            environment.ProcessChecker.Running = true;
            window = OpenWindow();
            Control<TextBox>(window, "ServerAddress").Text = "https://blocked.example.test";
            Click(window, "ReplaceKeyButton");
            Control<PasswordBox>(window, "ApiKeyInput").Password = "synthetic-live-retry-key";
            Control<CheckBox>(window, "InstallPluginOption").IsChecked = false;
            Assert.True(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.True(Control<Button>(window, "InstallPluginButton").IsEnabled);
            Assert.True(Control<Button>(window, "CancelChangesButton").IsEnabled);
            var beforeRunningSave = configurationPaths.ToDictionary(path => path, File.ReadAllBytes);
            var requestsBeforeRunningSave = environment.HttpHandler.Requests.Count;
            var commandsBeforeRunningSave = environment.ProcessRunner.Calls.Count;
            var runningMessageBoxes = messageBoxProbes.Last();
            var dialogsBeforeRunningSave = runningMessageBoxes.Dialogs.Count;
            ClickForProblem("ApplyButton", CloseConfirmation);
            runningMessageBoxes.AssertHealthy();
            Assert.Equal(dialogsBeforeRunningSave + 1, runningMessageBoxes.Dialogs.Count);
            var runningDialog = runningMessageBoxes.Dialogs.Last();
            Assert.Equal(window.Title, runningDialog.Title);
            Assert.Equal(CloseConfirmation, runningDialog.Message);
            Assert.True(environment.ProcessChecker.Running);
            Assert.True(runningDialog.OwnerDisabled);
            Assert.True(runningDialog.DialogActive);
            Assert.True(runningDialog.FocusInsideDialog);
            Assert.True(runningMessageBoxes.OwnerEnabled);
            Assert.Equal("https://blocked.example.test", Control<TextBox>(window, "ServerAddress").Text);
            Assert.Equal("synthetic-live-retry-key", Control<PasswordBox>(window, "ApiKeyInput").Password);
            Assert.False(Control<CheckBox>(window, "InstallPluginOption").IsChecked);
            Assert.True(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.True(Control<Button>(window, "InstallPluginButton").IsEnabled);
            Assert.True(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Assert.Equal(requestsBeforeRunningSave, environment.HttpHandler.Requests.Count);
            Assert.Equal(commandsBeforeRunningSave, environment.ProcessRunner.Calls.Count);
            foreach (var entry in beforeRunningSave)
            {
                Assert.Equal(entry.Value, File.ReadAllBytes(entry.Key));
            }

            Capture(window, "desktop-open-warning.png");
            runningMessageBoxes.AcceptNextConfirmation();
            Click(window, "ApplyButton");
            WaitUntil(window, () => Control<Button>(window, "VerifyButton").IsEnabled && Control<TextBlock>(window, "OperationStatus").Text.Contains("Настройки провайдера сохранены", StringComparison.Ordinal) && Control<TextBlock>(window, "SavedAddress").Text.Contains("blocked.example.test", StringComparison.Ordinal));
            Assert.False(environment.ProcessChecker.Running);
            Assert.Equal(dialogsBeforeRunningSave + 2, runningMessageBoxes.Dialogs.Count);
            Assert.Equal(requestsBeforeRunningSave + 2, environment.HttpHandler.Requests.Count);
            Assert.Equal(commandsBeforeRunningSave, environment.ProcessRunner.Calls.Count);
            Assert.Equal("https://blocked.example.test/backend-api/codex/models", environment.HttpHandler.Requests.Last().AbsoluteUri);
            Assert.Equal("synthetic-live-retry-key", environment.HttpHandler.Keys.Last());
            Assert.Contains("blocked.example.test/backend-api/codex", File.ReadAllText(Path.Combine(environment.Paths.CodexHome, "config.toml")));
            Assert.Equal("synthetic-live-retry-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, ".env"))));
            Assert.Equal("synthetic-live-retry-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, ".env"))));
            Assert.Equal(string.Empty, Control<PasswordBox>(window, "ApiKeyInput").Password);
            Assert.False(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.False(Control<Button>(window, "CancelChangesButton").IsEnabled);

            var installedDesktop = environment.DesktopLocator.Installation;
            window.Close();
            environment.DesktopLocator.Installation = null;
            window = OpenWindow();
            Assert.Contains("не найден", Control<TextBlock>(window, "DesktopStatus").Text);
            Assert.Equal(Visibility.Visible, Control<Button>(window, "GetDesktopButton").Visibility);
            Control<TextBox>(window, "ServerAddress").Text = "https://desktop-retry.example.test";
            Click(window, "ReplaceKeyButton");
            Control<PasswordBox>(window, "ApiKeyInput").Password = "synthetic-desktop-retry-key";
            Control<CheckBox>(window, "InstallPluginOption").IsChecked = false;
            Assert.True(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.True(Control<Button>(window, "InstallPluginButton").IsEnabled);
            var beforeMissingSave = configurationPaths.ToDictionary(path => path, File.ReadAllBytes);
            var requestsBeforeMissingSave = environment.HttpHandler.Requests.Count;
            var commandsBeforeMissingSave = environment.ProcessRunner.Calls.Count;
            ClickForProblem("ApplyButton", "ChatGPT Desktop не найден. Установите приложение для Windows и повторите настройку.");
            Assert.Equal("https://desktop-retry.example.test", Control<TextBox>(window, "ServerAddress").Text);
            Assert.Equal("synthetic-desktop-retry-key", Control<PasswordBox>(window, "ApiKeyInput").Password);
            Assert.True(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.True(Control<Button>(window, "InstallPluginButton").IsEnabled);
            Assert.Equal(requestsBeforeMissingSave, environment.HttpHandler.Requests.Count);
            Assert.Equal(commandsBeforeMissingSave, environment.ProcessRunner.Calls.Count);
            foreach (var entry in beforeMissingSave)
            {
                Assert.Equal(entry.Value, File.ReadAllBytes(entry.Key));
            }

            environment.DesktopLocator.Installation = installedDesktop;
            Click(window, "ApplyButton");
            WaitUntil(window, () => Control<Button>(window, "VerifyButton").IsEnabled && Control<TextBlock>(window, "OperationStatus").Text.Contains("Настройки провайдера сохранены", StringComparison.Ordinal) && Control<TextBlock>(window, "SavedAddress").Text.Contains("desktop-retry.example.test", StringComparison.Ordinal));
            Assert.Equal(requestsBeforeMissingSave + 2, environment.HttpHandler.Requests.Count);
            Assert.Equal(commandsBeforeMissingSave, environment.ProcessRunner.Calls.Count);
            Assert.Equal("https://desktop-retry.example.test/backend-api/codex/models", environment.HttpHandler.Requests.Last().AbsoluteUri);
            Assert.Equal("synthetic-desktop-retry-key", environment.HttpHandler.Keys.Last());
            Assert.Contains("desktop-retry.example.test/backend-api/codex", File.ReadAllText(Path.Combine(environment.Paths.CodexHome, "config.toml")));
            Assert.Equal("synthetic-desktop-retry-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, ".env"))));
            Assert.Equal("synthetic-desktop-retry-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(environment.Paths.PrivateProfileHome, ".env"))));
            Assert.Equal(string.Empty, Control<PasswordBox>(window, "ApiKeyInput").Password);
            Assert.False(Control<Button>(window, "ApplyButton").IsEnabled);
            Assert.False(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Assert.Contains("26.1106.6628.0", Control<TextBlock>(window, "DesktopStatus").Text);
            VerifyResetThroughControls();
            VerifyPluginOnlyRemovalThroughControls();
            VerifyLivePluginInstallationThroughControls();
            VerifyPluginVersionActionsThroughControls();
            Assert.Equal(7, messageBoxProbes.Sum(probe => probe.Dialogs.Count));
            foreach (var probe in messageBoxProbes)
            {
                probe.AssertHealthy();
            }
        }
        finally
        {
            window.Close();
            foreach (var probe in messageBoxProbes)
            {
                probe.Dispose();
            }
        }

        MainWindow OpenWindow()
        {
            var opened = new MainWindow(environment.CreateService(), _ =>
            {
                trayStarts++;
                return Task.CompletedTask;
            }, environment.Root, _ =>
            {
                Assert.True(environment.ProcessChecker.Running);
                environment.ProcessChecker.Running = false;
                return Task.FromResult(new DesktopSetupResult(true, false, false, false, false, "Closed test processes."));
            }) { ShowActivated = false, Left = -10000, Top = -10000 };
            messageBoxProbes.Add(new NativeMessageBoxProbe(opened));
            opened.Show();
            var expectedDesktop = environment.DesktopLocator.Installation?.Version ?? "не найден";
            WaitUntil(opened, () => Control<Button>(opened, "VerifyButton").IsEnabled && Control<TextBlock>(opened, "DesktopStatus").Text.Contains(expectedDesktop, StringComparison.Ordinal));
            Assert.Null(opened.FindName("RefreshStateButton"));
            AssertPluginCard(opened);
            opened.UpdateLayout();
            var settingsScrollViewer = Control<ScrollViewer>(opened, "SettingsScrollViewer");
            Assert.Equal(Visibility.Collapsed, settingsScrollViewer.ComputedVerticalScrollBarVisibility);
            Assert.InRange(settingsScrollViewer.ScrollableHeight, 0, 0.5);
            Assert.InRange(opened.ActualHeight, opened.MinHeight, opened.MaxHeight);
            if (environment.ProcessChecker.Running)
            {
                Assert.Equal("Для изменений провайдера и полной очистки утилита предложит закрыть Desktop и Codex.", Control<TextBlock>(opened, "LifecycleStatus").Text);
            }

            messageBoxProbes.Last().AssertHealthy();
            return opened;
        }

        void ClickForProblem(string action, string expectedMessage)
        {
            var probe = messageBoxProbes.Last();
            var before = probe.Dialogs.Count;
            Click(window, action);
            WaitUntil(window, () => Control<Button>(window, "VerifyButton").IsEnabled && probe.Dialogs.Count == before + 1);
            probe.AssertHealthy();
            Assert.Equal(expectedMessage, probe.Dialogs.Last().Message);
            Assert.True(probe.OwnerEnabled);
            Assert.Equal(string.Empty, Control<TextBlock>(window, "OperationStatus").Text);
            Assert.Equal(Visibility.Hidden, Control<TextBlock>(window, "OperationStatus").Visibility);
        }

        void VerifyInitialInstallThroughControls()
        {
            using var initialEnvironment = new SetupTestEnvironment();
            var initialWindow = new MainWindow(initialEnvironment.CreateService(), _ => Task.CompletedTask, initialEnvironment.Root) { ShowActivated = false, Left = -10000, Top = -10000 };
            messageBoxProbes.Add(new NativeMessageBoxProbe(initialWindow));
            initialWindow.Show();
            try
            {
                WaitUntil(initialWindow, () => Control<Button>(initialWindow, "VerifyButton").IsEnabled && Control<TextBlock>(initialWindow, "DesktopStatus").Text.Contains(initialEnvironment.DesktopLocator.Installation!.Version, StringComparison.Ordinal));
                Assert.Equal(string.Empty, Control<TextBox>(initialWindow, "ServerAddress").Text);
                Assert.Equal("Установить провайдера", Control<Button>(initialWindow, "ApplyButton").Content);
                Assert.Equal("Пользовательский провайдер (не установлен)", Control<TextBlock>(initialWindow, "ProviderHeading").Text);
                Assert.Equal(Visibility.Collapsed, Control<Button>(initialWindow, "SaveKeyButton").Visibility);
                Assert.Equal(Visibility.Collapsed, Control<Button>(initialWindow, "ToggleProviderButton").Visibility);
                Control<TextBox>(initialWindow, "ServerAddress").Text = "https://initial-install.example.test";
                Control<PasswordBox>(initialWindow, "ApiKeyInput").Password = "synthetic-initial-install-key";
                Assert.Equal(Visibility.Collapsed, Control<Button>(initialWindow, "SaveKeyButton").Visibility);
                Assert.False(Control<CheckBox>(initialWindow, "InstallPluginOption").IsChecked);
                Control<CheckBox>(initialWindow, "InstallPluginOption").IsChecked = true;
                Click(initialWindow, "ApplyButton");
                WaitUntil(initialWindow, () => Control<Button>(initialWindow, "VerifyButton").IsEnabled && File.Exists(Path.Combine(initialEnvironment.Paths.CodexHome, ".env")));
                var config = Toml.ToModel(File.ReadAllText(Path.Combine(initialEnvironment.Paths.CodexHome, "config.toml")));
                Assert.Equal("codex-lb", config["model_provider"]);
                Assert.Equal("synthetic-initial-install-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(initialEnvironment.Paths.CodexHome, ".env"))));
                Assert.Equal("synthetic-initial-install-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(initialEnvironment.Paths.PrivateProfileHome, ".env"))));
                Assert.Contains(initialEnvironment.ProcessRunner.Calls, call => call.Arguments.Take(2).SequenceEqual(["plugin", "add"]));
                var installedPackage = Assert.Single(Directory.EnumerateDirectories(initialEnvironment.Paths.PackageRoot));
                Assert.True(File.Exists(Path.Combine(installedPackage, "marketplace", "plugins", "custom-provider-limits", "plugin.json")));
                Assert.Equal("Пользовательский провайдер (установлен)", Control<TextBlock>(initialWindow, "ProviderHeading").Text);
                Assert.Equal("Сохранить изменения", Control<Button>(initialWindow, "ApplyButton").Content);
                Assert.False(Control<Button>(initialWindow, "ApplyButton").IsEnabled);
                Assert.Equal(Visibility.Collapsed, Control<Button>(initialWindow, "SaveKeyButton").Visibility);
                Assert.Equal(Visibility.Visible, Control<Button>(initialWindow, "ToggleProviderButton").Visibility);
                Assert.Equal(string.Empty, Control<PasswordBox>(initialWindow, "ApiKeyInput").Password);
                Capture(initialWindow, "initial-provider-installed.png");
            }
            finally
            {
                initialWindow.Close();
            }
        }

        void VerifyResetThroughControls()
        {
            Assert.Equal("Пользовательский провайдер (установлен)", Control<TextBlock>(window, "ProviderHeading").Text);
            Assert.True(Control<Button>(window, "ResetSettingsButton").IsEnabled);
            var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
            environment.WriteMarketplaceRegistration(false, true);
            File.AppendAllText(configPath, "\r\n[model_providers.other-provider]\r\nbase_url = \"https://other.example.test\"\r\n");
            var authPath = Path.Combine(environment.Paths.CodexHome, "auth.json");
            var chatPath = Path.Combine(environment.Paths.CodexHome, "sessions", "chat.jsonl");
            var workspacePath = Path.Combine(environment.Paths.CodexHome, "workspace.json");
            Directory.CreateDirectory(Path.GetDirectoryName(chatPath)!);
            File.WriteAllText(authPath, "{\"auth_mode\":\"chatgpt\",\"token\":\"synthetic-native-auth\"}");
            File.WriteAllText(chatPath, "{\"message\":\"preserved synthetic conversation\"}\r\n");
            File.WriteAllText(workspacePath, "{\"workspace\":\"preserved synthetic workspace\"}");
            var authBeforeLifecycle = File.ReadAllBytes(authPath);
            var preservedFiles = new[] { chatPath, workspacePath }.ToDictionary(path => path, File.ReadAllBytes);
            environment.ProcessRunner.Handler = (call, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (call.Arguments.SequenceEqual(["logout"]))
                {
                    File.Delete(authPath);
                    return Task.FromResult(new ProcessResult(0, "", "Successfully logged out"));
                }

                var config = Toml.ToModel(File.ReadAllText(configPath));
                if (call.Arguments.Take(2).SequenceEqual(["plugin", "remove"]))
                {
                    ((TomlTable)config["plugins"]).Remove(call.Arguments[2]);
                }
                else if (call.Arguments.Take(3).SequenceEqual(["plugin", "marketplace", "remove"]))
                {
                    ((TomlTable)config["marketplaces"]).Remove(call.Arguments[3]);
                }
                else
                {
                    throw new InvalidOperationException("Lifecycle actions must only issue plugin removal or logout commands.");
                }

                File.WriteAllText(configPath, Toml.FromModel(config));
                return Task.FromResult(new ProcessResult(0, "{}", ""));
            };

            window.Close();
            window = OpenWindow();
            Assert.True(Control<Button>(window, "RemovePluginButton").IsEnabled);
            Assert.True(Control<Button>(window, "ToggleProviderButton").IsEnabled);
            var providerKeyPath = Path.Combine(environment.Paths.CodexHome, ".env");
            var privateConfigPath = Path.Combine(environment.Paths.PrivateProfileHome, "config.toml");
            var privateKeyPath = Path.Combine(environment.Paths.PrivateProfileHome, ".env");
            var mainConfigBeforeSeparateKey = File.ReadAllBytes(configPath);
            var mainKeyBeforeSeparateKey = File.ReadAllBytes(providerKeyPath);
            var savedProviderAddress = Control<TextBox>(window, "ServerAddress").Text;
            Control<TextBox>(window, "ServerAddress").Text = "https://separate-key.example.test";
            Click(window, "ReplaceKeyButton");
            Control<PasswordBox>(window, "ApiKeyInput").Password = "synthetic-separate-server-key";
            Assert.Equal(Visibility.Visible, Control<Button>(window, "SaveKeyButton").Visibility);
            Click(window, "SaveKeyButton");
            WaitUntil(window, () => Control<Button>(window, "VerifyButton").IsEnabled && Control<TextBlock>(window, "OperationStatus").Text == "Ключ сохранён для указанного сервера.");
            Assert.Equal(mainConfigBeforeSeparateKey, File.ReadAllBytes(configPath));
            Assert.Equal(mainKeyBeforeSeparateKey, File.ReadAllBytes(providerKeyPath));
            Assert.Equal(authBeforeLifecycle, File.ReadAllBytes(authPath));
            Assert.Equal("https://separate-key.example.test", Control<TextBox>(window, "ServerAddress").Text);
            Assert.Equal(string.Empty, Control<PasswordBox>(window, "ApiKeyInput").Password);
            Assert.Equal(Visibility.Collapsed, Control<Button>(window, "SaveKeyButton").Visibility);
            Assert.Equal("synthetic-separate-server-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(privateKeyPath)));
            var requestsAfterSeparateKey = environment.HttpHandler.Requests.Count;
            Click(window, "VerifyButton");
            WaitUntil(window, () => Control<Button>(window, "VerifyButton").IsEnabled && environment.HttpHandler.Requests.Count == requestsAfterSeparateKey + 2);
            Assert.Equal("synthetic-separate-server-key", environment.HttpHandler.Keys.Last());
            Assert.Equal("https://separate-key.example.test/backend-api/codex/models", environment.HttpHandler.Requests.Last().AbsoluteUri);
            Assert.Equal(mainKeyBeforeSeparateKey, File.ReadAllBytes(providerKeyPath));
            Click(window, "CancelChangesButton");
            Assert.Equal(savedProviderAddress, Control<TextBox>(window, "ServerAddress").Text);
            var providerKeyBeforeNative = File.ReadAllBytes(providerKeyPath);
            var privateConfigBeforeNative = File.ReadAllBytes(privateConfigPath);
            var privateKeyBeforeNative = File.ReadAllBytes(privateKeyPath);
            var nativeRequests = environment.HttpHandler.Requests.Count;
            var nativeCommands = environment.ProcessRunner.Calls.Count;
            Control<TextBox>(window, "ServerAddress").Text = "https://preserved-native-draft.example.test";
            Click(window, "ReplaceKeyButton");
            Control<PasswordBox>(window, "ApiKeyInput").Password = "synthetic-native-draft-key";
            Control<CheckBox>(window, "InstallPluginOption").IsChecked = false;
            var filesBeforeNativeRefusal = Directory.GetFiles(environment.Root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
            environment.ProcessChecker.Running = true;
            ClickForProblem("ToggleProviderButton", CloseConfirmation);
            Assert.Equal(nativeRequests, environment.HttpHandler.Requests.Count);
            Assert.Equal(nativeCommands, environment.ProcessRunner.Calls.Count);
            foreach (var entry in filesBeforeNativeRefusal)
            {
                Assert.Equal(entry.Value, File.ReadAllBytes(entry.Key));
            }

            environment.ProcessChecker.Running = false;
            Click(window, "ToggleProviderButton");
            WaitUntil(window, () => Control<Button>(window, "VerifyButton").IsEnabled && Equals(Control<Button>(window, "ToggleProviderButton").Content, "Включить провайдера"));
            var nativeConfig = Toml.ToModel(File.ReadAllText(configPath));
            Assert.False(nativeConfig.ContainsKey("model_provider"));
            Assert.False(nativeConfig.ContainsKey("model"));
            Assert.False(nativeConfig.ContainsKey("model_reasoning_effort"));
            Assert.False(nativeConfig.ContainsKey("model_verbosity"));
            Assert.True(((TomlTable)nativeConfig["model_providers"]).ContainsKey("codex-lb"));
            Assert.True(((TomlTable)nativeConfig["plugins"]).ContainsKey("custom-provider-limits@custom-provider-local"));
            Assert.Equal(providerKeyBeforeNative, File.ReadAllBytes(providerKeyPath));
            Assert.Equal(privateConfigBeforeNative, File.ReadAllBytes(privateConfigPath));
            Assert.Equal(privateKeyBeforeNative, File.ReadAllBytes(privateKeyPath));
            Assert.Equal(authBeforeLifecycle, File.ReadAllBytes(authPath));
            Assert.Equal(nativeRequests, environment.HttpHandler.Requests.Count);
            Assert.Equal(nativeCommands, environment.ProcessRunner.Calls.Count);
            Assert.Equal("Пользовательский провайдер (установлен, отключён)", Control<TextBlock>(window, "ProviderHeading").Text);
            Assert.Equal("Сохранить изменения", Control<Button>(window, "ApplyButton").Content);
            Assert.Equal("Включить провайдера", Control<Button>(window, "ToggleProviderButton").Content);
            Assert.Equal(Visibility.Visible, Control<Button>(window, "ToggleProviderButton").Visibility);
            Assert.Equal("API-ключ сохранён на этом ПК", Control<TextBlock>(window, "KeyCredentialStatus").Text);
            Assert.Equal("https://preserved-native-draft.example.test", Control<TextBox>(window, "ServerAddress").Text);
            Assert.Equal("synthetic-native-draft-key", Control<PasswordBox>(window, "ApiKeyInput").Password);
            Assert.False(Control<CheckBox>(window, "InstallPluginOption").IsChecked);
            Assert.True(Control<Button>(window, "RemovePluginButton").IsEnabled);
            Capture(window, "native-provider-key-retained.png");

            Click(window, "CancelChangesButton");
            Control<CheckBox>(window, "InstallPluginOption").IsChecked = false;
            Assert.Equal("Сохранить изменения", Control<Button>(window, "ApplyButton").Content);
            Assert.Equal("Включить провайдера", Control<Button>(window, "ToggleProviderButton").Content);
            Assert.False(Control<Button>(window, "ApplyButton").IsEnabled);
            Click(window, "ToggleProviderButton");
            WaitUntil(window, () => Control<Button>(window, "VerifyButton").IsEnabled && Equals(Control<Button>(window, "ToggleProviderButton").Content, "Отключить провайдера"));
            Assert.Equal(nativeRequests, environment.HttpHandler.Requests.Count);
            Assert.Equal(nativeCommands, environment.ProcessRunner.Calls.Count);
            var configBeforePluginRemoval = File.ReadAllBytes(configPath);
            var providerBeforePluginRemoval = (TomlTable)((TomlTable)Toml.ToModel(File.ReadAllText(configPath))["model_providers"])["codex-lb"];
            var providerKeyBeforePluginRemoval = File.ReadAllBytes(providerKeyPath);
            var privateConfigBeforeRemoval = File.ReadAllBytes(privateConfigPath);
            var privateKeyBeforeRemoval = File.ReadAllBytes(privateKeyPath);
            var requestsBeforePluginRemoval = environment.HttpHandler.Requests.Count;
            var commandsBeforePluginRemoval = environment.ProcessRunner.Calls.Count;
            Control<TextBox>(window, "ServerAddress").Text = "https://preserved-removal-draft.example.test";
            Click(window, "ReplaceKeyButton");
            Control<PasswordBox>(window, "ApiKeyInput").Password = "synthetic-removal-draft-key";
            environment.ProcessChecker.Running = true;
            var dialogsBeforeLiveRemoval = messageBoxProbes.Sum(probe => probe.Dialogs.Count);
            Click(window, "RemovePluginButton");
            WaitUntil(window, () => Control<Button>(window, "VerifyButton").IsEnabled && !Control<Button>(window, "RemovePluginButton").IsEnabled);
            Assert.Equal(dialogsBeforeLiveRemoval, messageBoxProbes.Sum(probe => probe.Dialogs.Count));
            Assert.True(environment.ProcessChecker.Running);
            Assert.True(environment.ProcessRunner.Calls.Count > commandsBeforePluginRemoval);
            var removedPluginConfig = Toml.ToModel(File.ReadAllText(configPath));
            Assert.Equal("codex-lb", removedPluginConfig["model_provider"]);
            var retainedProvider = (TomlTable)((TomlTable)removedPluginConfig["model_providers"])["codex-lb"];
            Assert.Equal(providerBeforePluginRemoval.Keys.Order(), retainedProvider.Keys.Order());
            foreach (var entry in providerBeforePluginRemoval)
            {
                Assert.Equal(entry.Value, retainedProvider[entry.Key]);
            }

            Assert.False(((TomlTable)removedPluginConfig["plugins"]).ContainsKey("custom-provider-limits@custom-provider-local"));
            Assert.Equal(false, ((TomlTable)((TomlTable)removedPluginConfig["plugins"])["unrelated@personal"])["enabled"]);
            Assert.Equal(providerKeyBeforePluginRemoval, File.ReadAllBytes(providerKeyPath));
            Assert.Equal(privateConfigBeforeRemoval, File.ReadAllBytes(privateConfigPath));
            Assert.Equal(privateKeyBeforeRemoval, File.ReadAllBytes(privateKeyPath));
            Assert.Equal(authBeforeLifecycle, File.ReadAllBytes(authPath));
            Assert.Equal(requestsBeforePluginRemoval, environment.HttpHandler.Requests.Count);
            Assert.Equal("https://preserved-removal-draft.example.test", Control<TextBox>(window, "ServerAddress").Text);
            Assert.Equal("synthetic-removal-draft-key", Control<PasswordBox>(window, "ApiKeyInput").Password);
            Assert.Equal("API-ключ сохранён на этом ПК", Control<TextBlock>(window, "KeyCredentialStatus").Text);
            Assert.Contains("не установлен", Control<TextBlock>(window, "PluginStatus").Text);
            Capture(window, "plugin-removed-key-retained.png");

            environment.ProcessChecker.Running = false;
            window.Close();
            File.WriteAllBytes(configPath, configBeforePluginRemoval);
            window = OpenWindow();
            Assert.True(Control<Button>(window, "RemovePluginButton").IsEnabled);
            var filesBeforeBlockedReset = Directory.GetFiles(environment.Root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
            var contentBeforeBlockedReset = filesBeforeBlockedReset.ToDictionary(path => path, File.ReadAllBytes);
            environment.ProcessChecker.Running = true;
            Control<TextBox>(window, "ServerAddress").Text = "https://discarded-reset.example.test";
            Click(window, "ReplaceKeyButton");
            Control<PasswordBox>(window, "ApiKeyInput").Password = "synthetic-discarded-reset-key";
            Control<CheckBox>(window, "InstallPluginOption").IsChecked = true;
            var requestsBeforeReset = environment.HttpHandler.Requests.Count;
            var commandsBeforeReset = environment.ProcessRunner.Calls.Count;
            var resetMessageBoxes = messageBoxProbes.Last();
            var dialogsBeforeReset = resetMessageBoxes.Dialogs.Count;
            ClickForProblem("ResetSettingsButton", CloseConfirmation);
            resetMessageBoxes.AssertHealthy();
            Assert.Equal(dialogsBeforeReset + 1, resetMessageBoxes.Dialogs.Count);
            var resetDialog = resetMessageBoxes.Dialogs.Last();
            Assert.Equal(window.Title, resetDialog.Title);
            Assert.Equal(CloseConfirmation, resetDialog.Message);
            Assert.True(resetDialog.OwnerDisabled);
            Assert.True(resetDialog.DialogActive);
            Assert.True(resetDialog.FocusInsideDialog);
            Assert.True(resetMessageBoxes.OwnerEnabled);
            Assert.Equal("https://discarded-reset.example.test", Control<TextBox>(window, "ServerAddress").Text);
            Assert.Equal("synthetic-discarded-reset-key", Control<PasswordBox>(window, "ApiKeyInput").Password);
            Assert.True(Control<CheckBox>(window, "InstallPluginOption").IsChecked);
            Assert.True(Control<Button>(window, "ResetSettingsButton").IsEnabled);
            Assert.Equal(requestsBeforeReset, environment.HttpHandler.Requests.Count);
            Assert.Equal(commandsBeforeReset, environment.ProcessRunner.Calls.Count);
            Assert.Equal(filesBeforeBlockedReset, Directory.GetFiles(environment.Root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray());
            foreach (var entry in contentBeforeBlockedReset)
            {
                Assert.Equal(entry.Value, File.ReadAllBytes(entry.Key));
            }

            environment.ProcessChecker.Running = false;
            Click(window, "ResetSettingsButton");
            WaitUntil(window, () => Control<Button>(window, "VerifyButton").IsEnabled && !File.Exists(authPath) && !Directory.Exists(environment.Paths.PrivateProfileHome));
            Assert.Equal("Полная очистка завершена. Включён штатный провайдер OpenAI, выполнен выход из аккаунта Desktop.", Control<TextBlock>(window, "OperationStatus").Text);
            Assert.Equal("Пользовательский провайдер (не установлен)", Control<TextBlock>(window, "ProviderHeading").Text);
            Assert.False(Control<Button>(window, "ResetSettingsButton").IsEnabled);
            Assert.Equal(Visibility.Collapsed, Control<Button>(window, "ResetSettingsButton").Visibility);
            Assert.False(Control<Button>(window, "ToggleProviderButton").IsEnabled);
            Assert.Equal(Visibility.Collapsed, Control<Button>(window, "ToggleProviderButton").Visibility);
            Assert.Equal(Visibility.Collapsed, Control<Button>(window, "SaveKeyButton").Visibility);
            Assert.False(Control<Button>(window, "RemovePluginButton").IsEnabled);
            Assert.Equal("API-ключ ещё не сохранён", Control<TextBlock>(window, "KeyCredentialStatus").Text);
            Assert.False(File.Exists(authPath));
            Assert.Equal(string.Empty, Control<PasswordBox>(window, "ApiKeyInput").Password);
            Assert.Equal(Visibility.Visible, Control<StackPanel>(window, "KeyEditor").Visibility);
            Assert.Equal(Visibility.Collapsed, Control<DockPanel>(window, "SavedKeyRow").Visibility);
            Assert.False(Control<CheckBox>(window, "InstallPluginOption").IsChecked);
            Assert.False(Control<Button>(window, "CancelChangesButton").IsEnabled);
            Assert.False(Directory.Exists(environment.Paths.PrivateProfileHome));
            Assert.False(Directory.Exists(environment.Paths.PackageRoot));
            Assert.Equal(requestsBeforeReset, environment.HttpHandler.Requests.Count);
            var resetConfig = Toml.ToModel(File.ReadAllText(configPath));
            Assert.False(resetConfig.ContainsKey("model_provider"));
            Assert.False(resetConfig.ContainsKey("model"));
            Assert.False(resetConfig.ContainsKey("model_reasoning_effort"));
            Assert.False(resetConfig.ContainsKey("model_verbosity"));
            Assert.Equal(true, resetConfig["unrelated"]);
            var providers = Assert.IsType<TomlTable>(resetConfig["model_providers"]);
            Assert.False(providers.ContainsKey("codex-lb"));
            Assert.Equal("https://other.example.test", ((TomlTable)providers["other-provider"])["base_url"]);
            var plugins = Assert.IsType<TomlTable>(resetConfig["plugins"]);
            Assert.False(plugins.ContainsKey("custom-provider-limits@custom-provider-local"));
            Assert.Equal(false, ((TomlTable)plugins["unrelated@personal"])["enabled"]);
            Assert.False(resetConfig.TryGetValue("marketplaces", out var marketplaceValue) && ((TomlTable)marketplaceValue).ContainsKey("custom-provider-local"));
            var restoredEnvironment = File.ReadAllText(Path.Combine(environment.Paths.CodexHome, ".env"));
            Assert.Null(new CodexEnvEditor().GetApiKey(restoredEnvironment));
            Assert.Contains("OTHER_KEY=\"unchanged\"", restoredEnvironment);
            foreach (var entry in preservedFiles)
            {
                Assert.Equal(entry.Value, File.ReadAllBytes(entry.Key));
            }

            Assert.Contains(environment.ProcessRunner.Calls.Skip(commandsBeforeReset), call => call.Arguments.Take(3).SequenceEqual(["plugin", "remove", "custom-provider-limits@custom-provider-local"]));
            Assert.Contains(environment.ProcessRunner.Calls.Skip(commandsBeforeReset), call => call.Arguments.Take(4).SequenceEqual(["plugin", "marketplace", "remove", "custom-provider-local"]));
            var logoutCall = Assert.Single(environment.ProcessRunner.Calls.Skip(commandsBeforeReset), call => call.Arguments.SequenceEqual(["logout"]));
            Assert.Equal(environment.Paths.CodexHome, logoutCall.Environment!["CODEX_HOME"]);
            Assert.Equal(string.Empty, logoutCall.Environment["CODEX_API_KEY"]);
            Assert.Equal(string.Empty, logoutCall.Environment["OPENAI_API_KEY"]);
            Assert.Equal(string.Empty, logoutCall.Environment["CODEX_ACCESS_TOKEN"]);
            Assert.Equal(string.Empty, logoutCall.Environment["CODEXLB_API_KEY"]);
            Capture(window, "post-reset-openai.png");
        }

        void VerifyLivePluginInstallationThroughControls()
        {
            using var liveEnvironment = new SetupTestEnvironment();
            liveEnvironment.WriteProvider("https://saved-live.example.test", "synthetic-live-main-key");
            liveEnvironment.WritePrivateProfile("https://saved-live.example.test", "synthetic-live-private-key");
            liveEnvironment.ProcessChecker.Running = true;
            var authPath = Path.Combine(liveEnvironment.Paths.CodexHome, "auth.json");
            File.WriteAllText(authPath, "{\"auth_mode\":\"chatgpt\",\"token\":\"synthetic-live-native-auth\"}");
            var liveWindow = OpenLiveWindow();
            try
            {
                InstallWhileRunning("Установить плагин");
                liveWindow.Close();
                liveEnvironment.WriteMarketplaceRegistration(false, true);
                var cache = Path.Combine(liveEnvironment.Paths.CodexHome, "plugins", "cache", "custom-provider-local", "custom-provider-limits", "0.1.4");
                Directory.CreateDirectory(cache);
                File.WriteAllText(Path.Combine(cache, "plugin.json"), "{\"name\":\"custom-provider-limits\",\"version\":\"0.1.4\"}");
                liveWindow = OpenLiveWindow();
                InstallWhileRunning("Обновить плагин");
            }
            finally
            {
                liveWindow.Close();
            }

            MainWindow OpenLiveWindow()
            {
                var opened = new MainWindow(liveEnvironment.CreateService(), _ => Task.CompletedTask, liveEnvironment.Root) { ShowActivated = false, Left = -10000, Top = -10000 };
                messageBoxProbes.Add(new NativeMessageBoxProbe(opened));
                opened.Show();
                WaitUntil(opened, () => Control<Button>(opened, "VerifyButton").IsEnabled && Control<TextBlock>(opened, "DesktopStatus").Text.Contains(liveEnvironment.DesktopLocator.Installation!.Version, StringComparison.Ordinal));
                Assert.Equal("Для изменений провайдера и полной очистки утилита предложит закрыть Desktop и Codex.", Control<TextBlock>(opened, "LifecycleStatus").Text);
                return opened;
            }

            void InstallWhileRunning(string expectedAction)
            {
                Assert.Equal(expectedAction, Control<Button>(liveWindow, "InstallPluginButton").Content);
                var credentialFiles = new[]
                {
                    Path.Combine(liveEnvironment.Paths.CodexHome, "config.toml"),
                    Path.Combine(liveEnvironment.Paths.CodexHome, ".env"),
                    Path.Combine(liveEnvironment.Paths.PrivateProfileHome, "config.toml"),
                    Path.Combine(liveEnvironment.Paths.PrivateProfileHome, ".env"),
                    authPath
                }.ToDictionary(path => path, File.ReadAllBytes);
                var commandsBefore = liveEnvironment.ProcessRunner.Calls.Count;
                var requestsBefore = liveEnvironment.HttpHandler.Requests.Count;
                var keysBefore = liveEnvironment.HttpHandler.Keys.Count;
                var dialogsBefore = messageBoxProbes.Sum(probe => probe.Dialogs.Count);
                Control<TextBox>(liveWindow, "ServerAddress").Text = "https://unsaved-live-draft.example.test";
                Click(liveWindow, "ReplaceKeyButton");
                Control<PasswordBox>(liveWindow, "ApiKeyInput").Password = "synthetic-unsaved-live-draft-key";
                Control<CheckBox>(liveWindow, "InstallPluginOption").IsChecked = false;
                Click(liveWindow, "InstallPluginButton");
                WaitUntil(liveWindow, () => Control<Button>(liveWindow, "VerifyButton").IsEnabled && liveEnvironment.ProcessRunner.Calls.Count > commandsBefore && Control<TextBlock>(liveWindow, "OperationStatus").Text.Contains("Плагин лимитов", StringComparison.Ordinal));
                Assert.True(liveEnvironment.ProcessChecker.Running);
                Assert.Equal(dialogsBefore, messageBoxProbes.Sum(probe => probe.Dialogs.Count));
                Assert.Equal("https://unsaved-live-draft.example.test", Control<TextBox>(liveWindow, "ServerAddress").Text);
                Assert.Equal("synthetic-unsaved-live-draft-key", Control<PasswordBox>(liveWindow, "ApiKeyInput").Password);
                Assert.Equal(Visibility.Visible, Control<Button>(liveWindow, "SaveKeyButton").Visibility);
                Assert.False(Control<CheckBox>(liveWindow, "InstallPluginOption").IsChecked);
                foreach (var entry in credentialFiles)
                {
                    Assert.Equal(entry.Value, File.ReadAllBytes(entry.Key));
                }

                Assert.Contains(liveEnvironment.ProcessRunner.Calls.Skip(commandsBefore), call => call.Arguments.Take(2).SequenceEqual(["plugin", "add"]));
                Assert.DoesNotContain(liveEnvironment.ProcessRunner.Calls.Skip(commandsBefore), call => call.Arguments.SequenceEqual(["logout"]));
                Assert.All(liveEnvironment.HttpHandler.Requests.Skip(requestsBefore), request => Assert.Equal("https://saved-live.example.test/v1/usage", request.AbsoluteUri));
                Assert.All(liveEnvironment.HttpHandler.Keys.Skip(keysBefore), key => Assert.Equal("synthetic-live-private-key", key));
            }
        }

        void VerifyPluginVersionActionsThroughControls()
        {
            var installedStates = new[]
            {
                (Version: "0.3.0", Enabled: true),
                (Version: "0.3.0", Enabled: false),
                (Version: "0.1.4", Enabled: true),
                (Version: "0.1.4", Enabled: false)
            };
            foreach (var installedState in installedStates)
            {
                using var versionEnvironment = new SetupTestEnvironment();
                versionEnvironment.WriteProvider("https://plugin-version.example.test", "synthetic-plugin-version-key");
                var marketplace = versionEnvironment.WriteMarketplaceRegistration(false, installedState.Enabled);
                var manifest = "{\"name\":\"custom-provider-limits\",\"version\":\"" + installedState.Version + "\"}";
                File.WriteAllText(Path.Combine(marketplace, "plugins", "custom-provider-limits", "plugin.json"), manifest);
                var cache = Path.Combine(versionEnvironment.Paths.CodexHome, "plugins", "cache", "custom-provider-local", "custom-provider-limits", installedState.Version);
                Directory.CreateDirectory(cache);
                File.WriteAllText(Path.Combine(cache, "plugin.json"), manifest);
                var versionWindow = new MainWindow(versionEnvironment.CreateService(), _ => Task.CompletedTask, versionEnvironment.Root) { ShowActivated = false, Left = -10000, Top = -10000 };
                messageBoxProbes.Add(new NativeMessageBoxProbe(versionWindow));
                versionWindow.Show();
                try
                {
                    WaitUntil(versionWindow, () => Control<Button>(versionWindow, "VerifyButton").IsEnabled && Control<TextBlock>(versionWindow, "DesktopStatus").Text.Contains(versionEnvironment.DesktopLocator.Installation!.Version, StringComparison.Ordinal));
                    AssertPluginCard(versionWindow);
                    var current = installedState.Version == "0.3.0";
                    var expectedStatus = "Установлен · " + installedState.Version + (current ? " (актуален)" : string.Empty);
                    Assert.Equal(expectedStatus, Control<TextBlock>(versionWindow, "PluginStatus").Text);
                    var availableVersion = Control<TextBlock>(versionWindow, "AvailablePluginVersion");
                    Assert.Equal(current ? string.Empty : "Актуальная версия · 0.3.0", availableVersion.Text);
                    Assert.Equal(current ? Visibility.Collapsed : Visibility.Visible, availableVersion.Visibility);
                    Assert.Equal("Обновить плагин", Control<Button>(versionWindow, "InstallPluginButton").Content);
                    Assert.Equal(!current, Control<Button>(versionWindow, "InstallPluginButton").IsEnabled);
                    Assert.True(Control<Button>(versionWindow, "RemovePluginButton").IsEnabled);
                    Control<CheckBox>(versionWindow, "InstallPluginOption").IsChecked = true;
                    Assert.Equal(!current, Control<Button>(versionWindow, "InstallPluginButton").IsEnabled);
                    var requestsBefore = versionEnvironment.HttpHandler.Requests.Count;
                    Click(versionWindow, "VerifyButton");
                    WaitUntil(versionWindow, () => Control<Button>(versionWindow, "VerifyButton").IsEnabled && versionEnvironment.HttpHandler.Requests.Count == requestsBefore + 2 && Control<TextBlock>(versionWindow, "OperationStatus").Text.Contains("Подключение проверено", StringComparison.Ordinal));
                    Assert.Equal(expectedStatus, Control<TextBlock>(versionWindow, "PluginStatus").Text);
                    Assert.Equal(current ? string.Empty : "Актуальная версия · 0.3.0", availableVersion.Text);
                    Assert.Equal(current ? Visibility.Collapsed : Visibility.Visible, availableVersion.Visibility);
                    if (!current)
                    {
                        var status = Control<TextBlock>(versionWindow, "PluginStatus");
                        var statusBottom = status.TranslatePoint(new Point(0, status.ActualHeight), versionWindow);
                        var availableTop = availableVersion.TranslatePoint(new Point(0, 0), versionWindow);
                        var availableBottom = availableVersion.TranslatePoint(new Point(0, availableVersion.ActualHeight), versionWindow);
                        var option = Control<CheckBox>(versionWindow, "InstallPluginOption");
                        var optionTop = option.TranslatePoint(new Point(0, 0), versionWindow);
                        Assert.True(availableVersion.ActualHeight > 0);
                        Assert.True(availableTop.Y >= statusBottom.Y);
                        Assert.True(optionTop.Y >= availableBottom.Y);
                    }

                    Assert.Equal(!current, Control<Button>(versionWindow, "InstallPluginButton").IsEnabled);
                    Assert.True(Control<Button>(versionWindow, "RemovePluginButton").IsEnabled);
                    Click(versionWindow, "CancelChangesButton");
                    Assert.Equal(!current, Control<Button>(versionWindow, "InstallPluginButton").IsEnabled);
                    Assert.Empty(versionEnvironment.ProcessRunner.Calls);
                }
                finally
                {
                    versionWindow.Close();
                }
            }
        }

        void VerifyPluginOnlyRemovalThroughControls()
        {
            using var pluginEnvironment = new SetupTestEnvironment();
            Directory.CreateDirectory(pluginEnvironment.Paths.CodexHome);
            pluginEnvironment.WritePrivateProfile("https://plugin-only.example.test", "synthetic-plugin-only-key");
            pluginEnvironment.WriteMarketplaceRegistration(false, true);
            var configPath = Path.Combine(pluginEnvironment.Paths.CodexHome, "config.toml");
            var authPath = Path.Combine(pluginEnvironment.Paths.CodexHome, "auth.json");
            File.WriteAllText(authPath, "{\"auth_mode\":\"chatgpt\",\"token\":\"synthetic-plugin-only-auth\"}");
            var authBeforeRemoval = File.ReadAllBytes(authPath);
            var privateKeyPath = Path.Combine(pluginEnvironment.Paths.PrivateProfileHome, ".env");
            var keyBeforeRemoval = File.ReadAllBytes(privateKeyPath);
            pluginEnvironment.ProcessChecker.Running = true;
            pluginEnvironment.ProcessRunner.Handler = (call, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var config = Toml.ToModel(File.ReadAllText(configPath));
                if (call.Arguments.Take(2).SequenceEqual(["plugin", "remove"]))
                {
                    ((TomlTable)config["plugins"]).Remove(call.Arguments[2]);
                }
                else if (call.Arguments.Take(3).SequenceEqual(["plugin", "marketplace", "remove"]))
                {
                    ((TomlTable)config["marketplaces"]).Remove(call.Arguments[3]);
                }
                else
                {
                    throw new InvalidOperationException("Removing only the plugin must not log out or install a provider.");
                }

                File.WriteAllText(configPath, Toml.FromModel(config));
                return Task.FromResult(new ProcessResult(0, "{}", ""));
            };
            var pluginWindow = new MainWindow(pluginEnvironment.CreateService(), _ => Task.CompletedTask, pluginEnvironment.Root) { ShowActivated = false, Left = -10000, Top = -10000 };
            messageBoxProbes.Add(new NativeMessageBoxProbe(pluginWindow));
            pluginWindow.Show();
            try
            {
                WaitUntil(pluginWindow, () => Control<Button>(pluginWindow, "VerifyButton").IsEnabled && Control<Button>(pluginWindow, "RemovePluginButton").IsEnabled);
                Assert.Equal("Пользовательский провайдер (не установлен)", Control<TextBlock>(pluginWindow, "ProviderHeading").Text);
                Assert.Equal("API-ключ сохранён на этом ПК", Control<TextBlock>(pluginWindow, "KeyCredentialStatus").Text);
                Assert.False(Control<Button>(pluginWindow, "ToggleProviderButton").IsEnabled);
                Assert.Equal(Visibility.Collapsed, Control<Button>(pluginWindow, "ToggleProviderButton").Visibility);
                Assert.Equal(Visibility.Collapsed, Control<Button>(pluginWindow, "SaveKeyButton").Visibility);
                Capture(pluginWindow, "plugin-only-installed.png");
                Click(pluginWindow, "RemovePluginButton");
                WaitUntil(pluginWindow, () => Control<Button>(pluginWindow, "VerifyButton").IsEnabled && !Control<Button>(pluginWindow, "RemovePluginButton").IsEnabled);
                Assert.Equal("Пользовательский провайдер (не установлен)", Control<TextBlock>(pluginWindow, "ProviderHeading").Text);
                Assert.Equal("API-ключ сохранён на этом ПК", Control<TextBlock>(pluginWindow, "KeyCredentialStatus").Text);
                Assert.Equal(keyBeforeRemoval, File.ReadAllBytes(privateKeyPath));
                Assert.Equal(authBeforeRemoval, File.ReadAllBytes(authPath));
                Assert.False(File.Exists(Path.Combine(pluginEnvironment.Paths.CodexHome, ".env")));
                Assert.False(Toml.ToModel(File.ReadAllText(configPath)).ContainsKey("model_provider"));
                Assert.False(Toml.ToModel(File.ReadAllText(configPath)).ContainsKey("model_providers"));
                Assert.Empty(pluginEnvironment.HttpHandler.Requests);
                Capture(pluginWindow, "plugin-only-removed-key-retained.png");
            }
            finally
            {
                pluginWindow.Close();
            }
        }
    }

    private static void AssertPluginCard(MainWindow window)
    {
        Assert.Equal("Плагин Custom Provider Limits", Control<TextBlock>(window, "PluginHeading").Text);
        Assert.Null(window.FindName("PluginCredentialStatus"));
        Assert.Null(window.FindName("EnablePluginButton"));
        var card = Assert.IsType<StackPanel>(VisualTreeHelper.GetParent(Control<TextBlock>(window, "PluginHeading")));
        Assert.Collection(card.Children.Cast<UIElement>(), child => Assert.Same(Control<TextBlock>(window, "PluginHeading"), child), child => Assert.Same(Control<TextBlock>(window, "PluginStatus"), child), child => Assert.Same(Control<TextBlock>(window, "AvailablePluginVersion"), child), child => Assert.Same(Control<CheckBox>(window, "InstallPluginOption"), child), child => Assert.IsType<WrapPanel>(child));
    }

    private static T Control<T>(MainWindow window, string name) where T : class
    {
        return Assert.IsType<T>(window.FindName(name));
    }

    private static void Click(MainWindow window, string name)
    {
        var button = Control<Button>(window, name);
        Assert.Equal(Visibility.Visible, button.Visibility);
        Assert.True(button.IsEnabled, $"The setup action {name} must be enabled.");
        button.BringIntoView();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        window.UpdateLayout();
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void WaitUntil(MainWindow window, Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(10);
        }

        Assert.True(condition(), "The setup window did not reach the expected state.");
        window.UpdateLayout();
    }

    private static void Capture(MainWindow window, string fileName)
    {
        var directory = Environment.GetEnvironmentVariable("LUNA_SETUP_UI_EVIDENCE");
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(directory);
        using var output = File.Create(Path.Combine(directory, fileName));
        encoder.Save(output);
    }
}
