using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using LunaDesktopSetup.Core;
using OpencodeEtProxy.CodexLb;

namespace LunaDesktopSetup;

public partial class MainWindow : Window
{
    private readonly DesktopSetupService desktopSetupService;
    private readonly Func<CancellationToken, Task> startTray;
    private readonly Func<CancellationToken, Task<DesktopSetupResult>> closeBlockingProcesses;
    private readonly string defaultServerAddress;
    private readonly CancellationTokenSource cancellationTokenSource = new();
    private CancellationTokenSource? stateRefreshCancellation;
    private DesktopSetupState? state;
    private bool busy;
    private bool reuseSavedKey;
    private bool keyReplacementRequested;
    private string? verifiedBudgetServer;
    private bool upgradeBudget;
    private bool savedInstallPluginOption;
    private bool savedInstallTrayOption;
    private bool savedTrayAutoStartOption;

    public MainWindow(DesktopSetupService desktopSetupService) : this(desktopSetupService, ProviderLimitsTrayLauncher.StartAsync)
    {
    }

    public MainWindow(DesktopSetupService desktopSetupService, Func<CancellationToken, Task> startTray) : this(desktopSetupService, startTray, AppContext.BaseDirectory)
    {
    }

    public MainWindow(DesktopSetupService desktopSetupService, Func<CancellationToken, Task> startTray, string settingsDirectory)
        : this(desktopSetupService, startTray, settingsDirectory, desktopSetupService.CloseBlockingProcessesAsync)
    {
    }

    internal MainWindow(DesktopSetupService desktopSetupService, Func<CancellationToken, Task> startTray, string settingsDirectory, Func<CancellationToken, Task<DesktopSetupResult>> closeBlockingProcesses)
    {
        this.desktopSetupService = desktopSetupService;
        this.startTray = startTray;
        this.closeBlockingProcesses = closeBlockingProcesses;
        defaultServerAddress = ProviderConnectionSettings.ReadBaseUrl(settingsDirectory) ?? string.Empty;
        InitializeComponent();
        MaxWidth = SystemParameters.WorkArea.Width;
        MaxHeight = SystemParameters.WorkArea.Height;
        MinWidth = Math.Min(MinWidth, MaxWidth);
        MinHeight = Math.Min(MinHeight, MaxHeight);
        Width = Math.Min(Width, MaxWidth);
        ServerAddress.Text = defaultServerAddress;
        SetBusy(false);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await LoadStateAsync(true);
    }

    private async void Window_Activated(object? sender, EventArgs e)
    {
        if (IsLoaded && !busy)
        {
            await LoadStateAsync(false);
        }
    }

    private async void Verify_Click(object sender, RoutedEventArgs e)
    {
        await RunOperationAsync(desktopSetupService.VerifyAsync, "Проверяем подключение к провайдеру…", false);
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (upgradeBudget)
        {
            await RunOperationAsync((request, token) => desktopSetupService.ApplyAsync(request with { NativeUsageOnly = true }, token),
                "Подключаем лимит в /status…", false);
            return;
        }

        var progressMessage = state?.Provider.IsConfigured == true ? "Сохраняем настройки провайдера…" : "Устанавливаем провайдера…";
        await RunOperationAsync(async (request, token) =>
        {
            var result = await desktopSetupService.ApplyAsync(request, token);
            return request.InstallTray ? await StartInstalledTrayAsync(result, token) : result;
        }, progressMessage, true);
    }

    private async void UpdateModelCatalog_Click(object sender, RoutedEventArgs e)
    {
        var replaceLocalCatalog = state?.Provider.HasLocalCatalogOverride == true;
        await RunOperationAsync((_, token) => desktopSetupService.UpdateModelCatalogAsync(replaceLocalCatalog, token),
            "Обновляем каталог моделей…", false);
    }

    private async void InstallPlugin_Click(object sender, RoutedEventArgs e)
    {
        var progressMessage = state?.Plugin.IsInstalled == true ? "Обновляем плагин лимитов…" : "Устанавливаем плагин лимитов…";
        await RunOperationAsync(desktopSetupService.InstallPluginAsync, progressMessage, false);
    }

    private async void StartTray_Click(object sender, RoutedEventArgs e)
    {
        await RunOperationAsync(async (_, token) =>
        {
            try
            {
                await startTray(token);
                return new DesktopSetupResult(true, false, false, false, false, "Индикатор запущен. Значок доступен в области уведомлений Windows.");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return new DesktopSetupResult(false, false, false, false, false, "Не удалось запустить индикатор лимитов в трее. Повторите запуск.");
            }
        }, "Запускаем индикатор лимитов…", false);
    }

    private async void InstallTray_Click(object sender, RoutedEventArgs e)
    {
        var progressMessage = state?.Tray.IsInstalled == true ? "Обновляем индикатор лимитов…" : "Устанавливаем индикатор лимитов…";
        await RunOperationAsync(async (_, token) => await StartInstalledTrayAsync(await desktopSetupService.InstallTrayAsync(TrayAutoStartOption.IsChecked == true, token), token), progressMessage, false);
    }

    private async void RemoveTray_Click(object sender, RoutedEventArgs e)
    {
        await RunOperationAsync(async (_, token) =>
        {
            var result = await desktopSetupService.RemoveTrayAsync(token);
            if (result.Success)
            {
                InstallTrayOption.IsChecked = false;
                savedInstallTrayOption = false;
                TrayAutoStartOption.IsChecked = false;
                savedTrayAutoStartOption = false;
            }

            return result;
        }, "Удаляем индикатор лимитов…", false);
    }

    private async void TrayAutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || busy)
        {
            return;
        }

        if (state?.Tray.IsInstalled == true && state.Tray.AutoStart != (TrayAutoStartOption.IsChecked == true))
        {
            var enabled = TrayAutoStartOption.IsChecked == true;
            await RunOperationAsync((_, token) => desktopSetupService.SetTrayAutoStartAsync(enabled, token), "Сохраняем автозапуск индикатора…", false);
        }

        UpdateActionButtons();
    }

    private async Task<DesktopSetupResult> StartInstalledTrayAsync(DesktopSetupResult result, CancellationToken cancellationToken)
    {
        if (!result.Success)
        {
            return result;
        }

        try
        {
            ShowStatus("Запускаем индикатор лимитов…", true);
            await startTray(cancellationToken);
            return result with { Message = result.Message + " Индикатор запущен." };
        }
        catch
        {
            return result with { Success = false, Message = result.Message + " Не удалось запустить индикатор. Повторите запуск кнопкой «Запустить индикатор»." };
        }
    }

    private async void SaveKey_Click(object sender, RoutedEventArgs e)
    {
        await RunOperationAsync(async (request, cancellationToken) =>
        {
            var result = await desktopSetupService.SaveKeyAsync(request, cancellationToken);
            if (result.Success)
            {
                ApiKeyInput.Clear();
                keyReplacementRequested = false;
                reuseSavedKey = true;
            }

            return result;
        }, "Сохраняем ключ…", false);
    }

    private async void RemovePlugin_Click(object sender, RoutedEventArgs e)
    {
        await RunOperationAsync(async (_, cancellationToken) =>
        {
            var result = await desktopSetupService.RemovePluginAsync(cancellationToken);
            if (result.Success)
            {
                InstallPluginOption.IsChecked = false;
                savedInstallPluginOption = false;
            }

            return result;
        }, "Удаляем плагин лимитов…", false);
    }

    private async void ToggleProvider_Click(object sender, RoutedEventArgs e)
    {
        var disable = state?.Provider.IsActive == true || state?.HasPendingNativeSelection == true;
        await RunOperationAsync((_, token) => disable ? desktopSetupService.UseOpenAiAsync(token) : desktopSetupService.EnableProviderAsync(token), disable ? "Отключаем пользовательского провайдера…" : "Включаем пользовательского провайдера…", false);
    }

    private async void ResetSettings_Click(object sender, RoutedEventArgs e)
    {
        await RunOperationAsync(async (_, cancellationToken) =>
        {
            var result = await desktopSetupService.ResetAsync(cancellationToken);
            if (result.Success || result.RequiresManualLogout)
            {
                InstallPluginOption.IsChecked = false;
                savedInstallPluginOption = false;
            }

            return result;
        }, "Удаляем настройки и выходим из аккаунта…", true);
    }

    private void ReplaceKey_Click(object sender, RoutedEventArgs e)
    {
        keyReplacementRequested = true;
        reuseSavedKey = false;
        UpdateKeyEditor();
        ApiKeyInput.Focus();
    }

    private void KeepSavedKey_Click(object sender, RoutedEventArgs e)
    {
        ApiKeyInput.Clear();
        keyReplacementRequested = false;
        reuseSavedKey = true;
        UpdateKeyEditor();
    }

    private void CancelChanges_Click(object sender, RoutedEventArgs e)
    {
        RestoreSavedInputs();
        UpdateKeyEditor();
        ShowStatus("Изменения отменены. Восстановлены сохранённые настройки.", true);
    }

    private void Settings_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
        {
            UpdateActionButtons();
        }
    }

    private void GetDesktop_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://chatgpt.com/download/") { UseShellExecute = true });
        }
        catch
        {
            ShowStatus("Откройте chatgpt.com/download в браузере и установите ChatGPT Desktop.", false);
        }
    }

    private async Task LoadStateAsync(bool restoreInputs)
    {
        if (busy || stateRefreshCancellation is not null || cancellationTokenSource.IsCancellationRequested)
        {
            return;
        }

        using var refreshCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationTokenSource.Token);
        stateRefreshCancellation = refreshCancellation;
        ShowStatus("Проверяем состояние ChatGPT Desktop…", true);
        try
        {
            var detected = await desktopSetupService.DetectAsync(refreshCancellation.Token);
            if (refreshCancellation.IsCancellationRequested)
            {
                return;
            }

            state = detected;
            RenderState(restoreInputs);
            ShowStatus(state.StatusMessage, true);
        }
        catch (OperationCanceledException) when (refreshCancellation.IsCancellationRequested)
        {
        }
        catch
        {
            if (!refreshCancellation.IsCancellationRequested)
            {
                ShowStatus("Не удалось проверить установку. Повторите сохранение или перезапустите окно настройки.", false);
            }
        }
        finally
        {
            stateRefreshCancellation = null;
            if (!cancellationTokenSource.IsCancellationRequested)
            {
                SetBusy(busy);
            }
        }
    }

    private async Task RunOperationAsync(Func<DesktopSetupRequest, CancellationToken, Task<DesktopSetupResult>> operation, string progressMessage, bool providerSavedOnSuccess)
    {
        if (busy)
        {
            return;
        }

        var request = new DesktopSetupRequest(ServerAddress.Text.Trim(), reuseSavedKey ? string.Empty : ApiKeyInput.Password, reuseSavedKey, InstallPluginOption.IsChecked == true)
        {
            InstallTray = InstallTrayOption.IsChecked == true,
            AutoStartTray = TrayAutoStartOption.IsChecked == true,
            ActivateProvider = state?.Provider.IsConfigured != true || state.Provider.IsActive
        };
        SetBusy(true);
        ShowStatus(progressMessage, true);
        DesktopSetupResult? result = null;
        try
        {
            var token = cancellationTokenSource.Token;
            result = await operation(request, token);
            if (result.RequiresDesktopClosed)
            {
                if (!ConfirmClosingCodex())
                {
                    ShowStatus(string.Empty, true);
                    return;
                }

                ShowStatus("Закрываем ChatGPT Desktop и процессы Codex…", true);
                result = await closeBlockingProcesses(token);
                if (result.Success)
                {
                    ShowStatus(progressMessage, true);
                    result = await operation(request, token);
                }
            }

            if (result.Success && providerSavedOnSuccess)
            {
                ApiKeyInput.Clear();
                keyReplacementRequested = false;
                reuseSavedKey = true;
                savedInstallPluginOption = InstallPluginOption.IsChecked == true;
                savedInstallTrayOption = InstallTrayOption.IsChecked == true;
                savedTrayAutoStartOption = TrayAutoStartOption.IsChecked == true;
            }

            ShowStatus("Проверяем состояние ChatGPT Desktop…", true);
            state = await desktopSetupService.DetectAsync(cancellationTokenSource.Token);
            verifiedBudgetServer = result.NativeUsageAvailable && request.ReuseSavedKey ? request.BaseUrl : null;
            RenderState(result.Success && providerSavedOnSuccess);
            ShowStatus(result.Message, result.Success && !result.RequiresManualLogout, result.DiagnosticReport);
        }
        catch (OperationCanceledException)
        {
            ShowStatus("Операция остановлена. Проверьте сохранённые настройки перед повторной попыткой.", false);
        }
        catch
        {
            if (result is { Success: false } or { RequiresManualLogout: true })
            {
                ShowStatus(result.Message, false, result.DiagnosticReport);
            }
            else
            {
                ShowStatus("Не удалось завершить операцию. Проверьте сохранённые настройки перед повторной попыткой.", false);
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private bool ConfirmClosingCodex()
    {
        const string message = "Закрыть ChatGPT Desktop и процессы Codex в этом сеансе Windows, чтобы продолжить?\n\nЕсли они не закроются сами, утилита завершит их принудительно. Текущая работа в этих приложениях может прерваться.";
        return MessageBox.Show(this, message, Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private void RenderState(bool restoreInputs)
    {
        if (state is null)
        {
            return;
        }

        DesktopStatus.Text = state.Desktop is null ? "ChatGPT Desktop не найден" : $"ChatGPT Desktop · {state.Desktop.Version}";
        GetDesktopButton.Visibility = state.Desktop is null ? Visibility.Visible : Visibility.Collapsed;
        LifecycleStatus.Text = state.Desktop is null ? "Установите ChatGPT Desktop, затем повторите установку провайдера." : state.DesktopRunning ? "Для изменений провайдера и полной очистки утилита предложит закрыть Desktop и Codex." : "Можно изменять провайдера и управлять плагином и индикатором.";
        ProviderHeading.Text = state.Provider switch
        {
            { StatusKnown: false } => "Пользовательский провайдер (статус неизвестен)",
            { IsConfigured: false } => "Пользовательский провайдер (не установлен)",
            { IsActive: false } => "Пользовательский провайдер (установлен, отключён)",
            _ => "Пользовательский провайдер (установлен)"
        };
        ProviderStatus.Text = state.Provider switch
        {
            { StatusKnown: false } => "Не удалось проверить настройки провайдера. Проверьте доступ к папке настроек или обратитесь за помощью.",
            { IsActive: true } => "Используется пользовательский провайдер.",
            _ when state.IsNativeProviderActive => "Используется штатный провайдер OpenAI.",
            { IsConfigured: false } => "Укажите адрес сервера и ключ для установки.",
            _ => "Для подключения нажмите «Включить провайдера»."
        };
        KeyCredentialStatus.Text = state.HasSavedKey ? "API-ключ сохранён на этом ПК" : "API-ключ ещё не сохранён";
        KeyCredentialStatus.Foreground = new SolidColorBrush(state.HasSavedKey ? Color.FromRgb(123, 222, 187) : Color.FromRgb(169, 179, 176));
        var savedAddress = state.Provider.BaseUrl ?? state.PrivateProfile.BaseUrl;
        SavedAddress.Text = string.IsNullOrWhiteSpace(savedAddress) ? string.Empty : $"Сохранённый адрес · {savedAddress}";
        PluginStatus.Text = state switch
        {
            { Plugin: { IsInstalled: true } } => $"Установлен · {state.Plugin.InstalledVersion}{(IsPluginCurrent() ? " (актуален)" : string.Empty)}",
            { HasLimitsPlugin: true } => "Найдены компоненты плагина лимитов",
            _ => "Плагин ещё не установлен"
        };
        var showAvailableVersion = state.Plugin.IsInstalled && state.Plugin.AvailableVersion is not null && !IsPluginCurrent();
        AvailablePluginVersion.Text = showAvailableVersion ? $"Актуальная версия · {state.Plugin.AvailableVersion}" : string.Empty;
        AvailablePluginVersion.Visibility = showAvailableVersion ? Visibility.Visible : Visibility.Collapsed;
        InstallPluginButton.Content = state.Plugin.IsInstalled ? "Обновить плагин" : "Установить плагин";
        TrayStatus.Text = state.Tray switch
        {
            { StatusKnown: false } => "Статус индикатора неизвестен",
            { IsInstalled: true, IsRunning: true } => "Установлен, запущен",
            { IsInstalled: true } => "Установлен, остановлен",
            { IsRunning: true } => "Запущен без установки",
            _ => "Индикатор не установлен"
        };
        InstallTrayButton.Visibility = state.Tray.IsCurrent ? Visibility.Collapsed : Visibility.Visible;
        InstallTrayButton.Content = state.Tray.IsInstalled ? "Обновить индикатор" : "Установить индикатор";
        if (restoreInputs || state.Tray.IsInstalled)
        {
            savedTrayAutoStartOption = state.Tray.AutoStart;
            TrayAutoStartOption.IsChecked = savedTrayAutoStartOption;
        }
        if (restoreInputs)
        {
            RestoreSavedInputs();
        }
        else if (ApiKeyInput.Password.Length == 0 && !keyReplacementRequested)
        {
            reuseSavedKey = state.Provider.HasSavedKey || state.PrivateProfile.HasSavedKey;
        }

        UpdateKeyEditor();
    }

    private string GetSavedServerAddress()
    {
        return state?.Provider.BaseUrl ?? state?.PrivateProfile.BaseUrl ?? defaultServerAddress;
    }

    private bool HasPendingInputChanges()
    {
        return !SameServer(ServerAddress.Text, GetSavedServerAddress()) || keyReplacementRequested || ApiKeyInput.Password.Length > 0 || (InstallPluginOption.IsChecked == true) != savedInstallPluginOption || (InstallTrayOption.IsChecked == true) != savedInstallTrayOption || (TrayAutoStartOption.IsChecked == true) != savedTrayAutoStartOption;
    }

    private void RestoreSavedInputs()
    {
        ServerAddress.Text = GetSavedServerAddress();
        ApiKeyInput.Clear();
        keyReplacementRequested = false;
        reuseSavedKey = state?.Provider.HasSavedKey == true || state?.PrivateProfile.HasSavedKey == true;
        InstallPluginOption.IsChecked = savedInstallPluginOption;
        InstallTrayOption.IsChecked = savedInstallTrayOption;
        TrayAutoStartOption.IsChecked = savedTrayAutoStartOption;
    }

    private void UpdateKeyEditor()
    {
        var hasSavedKey = state?.Provider.HasSavedKey == true || state?.PrivateProfile.HasSavedKey == true;
        SavedKeyRow.Visibility = hasSavedKey && reuseSavedKey ? Visibility.Visible : Visibility.Collapsed;
        KeyEditor.Visibility = hasSavedKey && reuseSavedKey ? Visibility.Collapsed : Visibility.Visible;
        KeepSavedKeyButton.Visibility = hasSavedKey ? Visibility.Visible : Visibility.Collapsed;
        SaveKeyButton.Visibility = hasSavedKey && keyReplacementRequested ? Visibility.Visible : Visibility.Collapsed;
        UpdateActionButtons();
    }

    private void SetBusy(bool value)
    {
        busy = value;
        if (value)
        {
            stateRefreshCancellation?.Cancel();
        }

        var enabled = !value && state is not null;
        OperationProgress.Visibility = value ? Visibility.Visible : Visibility.Hidden;
        VerifyButton.IsEnabled = enabled;
        ServerAddress.IsEnabled = enabled;
        ApiKeyInput.IsEnabled = enabled;
        ReplaceKeyButton.IsEnabled = enabled;
        KeepSavedKeyButton.IsEnabled = enabled;
        InstallPluginOption.IsEnabled = enabled;
        InstallTrayOption.IsEnabled = enabled;
        TrayAutoStartOption.IsEnabled = enabled;
        UpdateActionButtons();
    }

    private void UpdateActionButtons()
    {
        var canAct = !busy && state is not null;
        var hasEdits = HasPendingInputChanges();
        var isConfigured = state?.Provider.IsConfigured == true;
        var isActive = state?.Provider.IsActive == true;
        var hasAddressChanges = !SameServer(ServerAddress.Text, GetSavedServerAddress());
        upgradeBudget = isConfigured && !hasAddressChanges && !keyReplacementRequested && state!.Provider.HasSavedKey &&
            !state.Provider.HasNativeUsage && verifiedBudgetServer is not null && SameServer(verifiedBudgetServer, ServerAddress.Text);
        var needsSave = !isConfigured || hasAddressChanges || upgradeBudget;
        var needsCatalog = state?.Provider.NeedsCatalogUpgrade == true;
        UpdateModelCatalogButton.Visibility = needsCatalog ? Visibility.Visible : Visibility.Collapsed;
        UpdateModelCatalogButton.IsEnabled = canAct && needsCatalog && !hasAddressChanges;
        var usesLocalCatalog = state?.Provider.HasLocalCatalogOverride == true;
        UpdateModelCatalogButton.ToolTip = usesLocalCatalog ? "Отключить локальный файл каталога в пользовательском конфиге и получать модели с сервера провайдера." : "Настроить получение списка моделей с сохранённого сервера.";
        ApplyButton.Content = upgradeBudget ? "Включить лимит в /status" : isConfigured ? "Сохранить изменения" : "Установить провайдера";
        ApplyButton.IsEnabled = canAct && needsSave;
        ApplyButton.ToolTip = upgradeBudget ? "Добавить только адрес проверки лимита в настройки провайдера." : needsSave ? "Применить адрес, ключ и выбранные компоненты лимитов." : "Адрес сервера уже сохранён.";
        SaveKeyButton.IsEnabled = canAct && keyReplacementRequested && ApiKeyInput.Password.Length > 0;
        CancelChangesButton.IsEnabled = canAct && hasEdits;
        CancelChangesButton.ToolTip = hasEdits ? "Восстановить сохранённые настройки." : "Изменений для отмены нет.";
        InstallPluginButton.IsEnabled = canAct && !IsPluginCurrent();
        InstallTrayButton.IsEnabled = canAct && state?.HasSavedKey == true && state.Tray.IsCurrent == false;
        InstallTrayButton.ToolTip = state?.Tray.IsCurrent == true ? "Установлена текущая версия индикатора." : "Установить индикатор лимитов с выбранным автозапуском.";
        StartTrayButton.Visibility = state?.Tray.IsInstalled == true ? Visibility.Visible : Visibility.Collapsed;
        StartTrayButton.IsEnabled = canAct && state is { HasSavedKey: true, Tray: { IsInstalled: true, IsRunning: false, StatusKnown: true } };
        StartTrayButton.ToolTip = state?.Tray.IsRunning == true ? "Индикатор уже запущен." : "Запустить установленный индикатор.";
        RemoveTrayButton.IsEnabled = canAct && (state?.Tray.IsInstalled == true || state?.Tray.IsRunning == true || state?.Tray.StatusKnown == false);
        RemoveTrayButton.ToolTip = "Удалить индикатор и его автозапуск с сохранением провайдера, ключа и плагина.";
        RemovePluginButton.IsEnabled = canAct && state?.HasLimitsPlugin == true;
        ToggleProviderButton.IsEnabled = canAct && isConfigured;
        ToggleProviderButton.Visibility = isConfigured ? Visibility.Visible : Visibility.Collapsed;
        ToggleProviderButton.Content = state?.HasPendingNativeSelection == true ? "Завершить отключение" : isActive ? "Отключить провайдера" : "Включить провайдера";
        ToggleProviderButton.ToolTip = isActive || state?.HasPendingNativeSelection == true ? "Вернуть штатный OpenAI с сохранением адреса, ключа, плагина и входа в аккаунт." : "Включить сохранённого пользовательского провайдера.";
        var hasSetup = state?.HasCustomSetup == true;
        ResetSettingsButton.IsEnabled = canAct && hasSetup;
        ResetSettingsButton.Visibility = hasSetup ? Visibility.Visible : Visibility.Collapsed;
        ResetSettingsButton.ToolTip = "Удалить сохранённый ключ, настройки пользовательского провайдера и плагин лимитов, вернуть OpenAI и выйти из аккаунта Desktop.";
        SavedAddress.Visibility = !string.IsNullOrWhiteSpace(SavedAddress.Text) && !SameServer(ServerAddress.Text, GetSavedServerAddress()) ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool IsPluginCurrent()
    {
        var plugin = state?.Plugin;
        return plugin is { IsInstalled: true, AvailableVersion: not null } && plugin.InstalledVersion == plugin.AvailableVersion;
    }

    internal void ShowStatus(string message, bool success, string? diagnosticReport = null)
    {
        OperationStatus.Text = success ? message : string.Empty;
        OperationStatus.Visibility = success && !string.IsNullOrWhiteSpace(message) ? Visibility.Visible : Visibility.Hidden;
        if (!success)
        {
            if (string.IsNullOrWhiteSpace(diagnosticReport))
            {
                MessageBox.Show(this, message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                var dialog = new SetupErrorDialog(message, diagnosticReport) { Owner = this };
                dialog.ShowDialog();
            }
        }
    }

    private static bool SameServer(string first, string second)
    {
        try
        {
            return new CodexLbConnection(first).BaseUri.Equals(new CodexLbConnection(second).BaseUri);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (busy)
        {
            e.Cancel = true;
            MessageBox.Show(this, "Дождитесь завершения текущей операции перед закрытием окна.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        cancellationTokenSource.Cancel();
        cancellationTokenSource.Dispose();
    }
}
