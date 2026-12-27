using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Net;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.CodexLb;
using OpencodeEtProxy.Processes;
using Tomlyn;
using Tomlyn.Model;

namespace LunaDesktopSetup.Core;

public sealed class DesktopSetupService
{
    private readonly DesktopSetupPaths paths;
    private readonly IDesktopLocator desktopLocator;
    private readonly ICodexProcessChecker processChecker;
    private readonly CodexLbClient codexLbClient;
    private readonly LunaPrivateProfile privateProfile;
    private readonly LunaPluginPackage pluginPackage;
    private readonly IProcessRunner processRunner;
    private readonly DesktopLifecycleJournal lifecycleJournal;
    private readonly ProviderLimitsTrayInstallation providerLimitsTrayInstallation;
    private readonly Func<string> applicationSource;
    private readonly Version applicationVersion;
    private readonly bool captureDiagnostics;
    private readonly SemaphoreSlim mutation = new(1, 1);
    private readonly CodexEnvEditor codexEnvEditor = new();

    public DesktopSetupService(DesktopSetupPaths paths, IDesktopLocator desktopLocator, ICodexProcessChecker processChecker, IProcessRunner processRunner, CodexLbClient codexLbClient, Func<Stream> openPayload) : this(paths, desktopLocator, processChecker, processRunner, codexLbClient, openPayload, new WindowsProviderLimitsTrayStartup(), () => Environment.ProcessPath ?? string.Empty)
    {
    }

    public DesktopSetupService(DesktopSetupPaths paths, IDesktopLocator desktopLocator, ICodexProcessChecker processChecker, IProcessRunner processRunner, CodexLbClient codexLbClient, Func<Stream> openPayload, IProviderLimitsTrayStartup providerLimitsTrayStartup, Func<string> applicationSource, bool captureDiagnostics = false, Version? applicationVersion = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(desktopLocator);
        ArgumentNullException.ThrowIfNull(processChecker);
        ArgumentNullException.ThrowIfNull(processRunner);
        ArgumentNullException.ThrowIfNull(codexLbClient);
        ArgumentNullException.ThrowIfNull(openPayload);
        ArgumentNullException.ThrowIfNull(providerLimitsTrayStartup);
        ArgumentNullException.ThrowIfNull(applicationSource);
        this.paths = paths with
        {
            CodexHome = Path.GetFullPath(paths.CodexHome),
            PrivateProfileHome = Path.GetFullPath(paths.PrivateProfileHome),
            PackageRoot = Path.GetFullPath(paths.PackageRoot),
            WorkingDirectory = Path.GetFullPath(paths.WorkingDirectory),
            UserProfile = Path.GetFullPath(paths.UserProfile)
        };
        if (string.Equals(this.paths.CodexHome, this.paths.PrivateProfileHome, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Основной и отдельный профили должны находиться в разных каталогах.", nameof(paths));
        }

        this.desktopLocator = desktopLocator;
        this.processChecker = processChecker;
        this.codexLbClient = codexLbClient;
        this.processRunner = processRunner;
        privateProfile = new LunaPrivateProfile(this.paths.PrivateProfileHome, Path.Combine(this.paths.WorkingDirectory, "recovery", "private-profile.json"));
        pluginPackage = new LunaPluginPackage(this.paths, processRunner, openPayload);
        lifecycleJournal = new DesktopLifecycleJournal(this.paths);
        providerLimitsTrayInstallation = new ProviderLimitsTrayInstallation(this.paths, providerLimitsTrayStartup);
        this.applicationSource = applicationSource;
        this.applicationVersion = applicationVersion ?? typeof(DesktopSetupService).Assembly.GetName().Version!;
        this.captureDiagnostics = captureDiagnostics;
    }


    public static DesktopSetupService Create(Func<Stream> openPayload)
    {
        var processRunner = new SystemProcessRunner();
        var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var paths = DesktopSetupPaths.FromCurrentUser();
        return new DesktopSetupService(paths, new WindowsDesktopLocator(processRunner), new CodexProcessChecker(), processRunner, new CodexLbClient(httpClient), openPayload,
            new WindowsProviderLimitsTrayStartup(), () => Environment.ProcessPath ?? string.Empty, captureDiagnostics: true);
    }

    public async Task<DesktopSetupState> DetectAsync(CancellationToken cancellationToken)
    {
        var messages = new List<string>();
        DesktopInstallation? desktop = null;
        try
        {
            desktop = await desktopLocator.LocateAsync(cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            messages.Add("Не удалось проверить установку Desktop. Проверьте доступ к установленному приложению Windows.");
        }

        if (desktop is null)
        {
            messages.Add("ChatGPT Desktop не найден. Установите приложение для Windows и повторите нужное действие.");
        }

        ProviderSetupState provider;
        try
        {
            provider = ReadProvider();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            provider = new ProviderSetupState(null, false, false, false) { StatusKnown = false };
            messages.Add("Не удалось прочитать настройки провайдера. Проверьте доступ к папке настроек или обратитесь за помощью.");
        }

        PrivateProfileSetupState profile;
        try
        {
            profile = privateProfile.ReadState();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            profile = new PrivateProfileSetupState(null, false, Directory.Exists(paths.PrivateProfileHome));
            messages.Add("Настройки просмотра лимитов недоступны или изменены вручную. Обратитесь за помощью перед повторной настройкой.");
        }

        string? availableVersion = null;
        try
        {
            availableVersion = pluginPackage.ReadVersion();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            messages.Add("Встроенный пакет лимитов недоступен. Загрузите приложение настройки повторно.");
        }

        var installedVersion = ReadInstalledVersion();
        try
        {
            pluginPackage.ValidateExistingSource();
        }
        catch
        {
            messages.Add("Не удалось проверить установленный плагин лимитов. Обратитесь за помощью перед его обновлением.");
        }

        if (privateProfile.HasPendingRecovery || pluginPackage.HasPendingRecovery)
        {
            messages.Add("Предыдущее сохранение настроек просмотра лимитов не завершено. Проверьте сохранённые данные перед повторной настройкой.");
        }

        if (lifecycleJournal.Exists)
        {
            messages.Add("Предыдущее действие настройки не завершено. Повторите соответствующее действие.");
        }

        TraySetupState tray;
        try
        {
            tray = providerLimitsTrayInstallation.ReadState();
        }
        catch
        {
            tray = new TraySetupState(false, false, false, false) { StatusKnown = false };
            messages.Add("Не удалось проверить индикатор лимитов. Проверьте его установку перед изменением настроек.");
        }

        return new DesktopSetupState(desktop, paths.CodexHome, provider, profile, new PluginSetupState(installedVersion is not null, installedVersion, availableVersion), IsDesktopRunning(), messages.Count == 0 ? string.Empty : string.Join(" ", messages))
        {
            Tray = tray,
            HasCustomSetup = HasCustomSetup(provider, profile) || tray.IsInstalled || tray.IsRunning,
            HasSavedKey = provider.HasSavedKey || profile.HasSavedKey,
            HasLimitsPlugin = HasLimitsPlugin(),
            IsNativeProviderActive = provider.StatusKnown && IsNativeProviderActive(),
            HasPendingNativeSelection = HasPendingNativeSelection()
        };
    }

    private static string DescribeNativeUsage(NativeUsage? usage)
    {
        if (usage is null)
        {
            return "Нет доступного лимита для /status.";
        }

        if (usage.RemainingPercent is not { } left)
        {
            return "В /status доступен месячный бюджет ключа в USD.";
        }

        var source = usage.Source switch { "account" => "аккаунт", "pool" => "пул аккаунтов", _ => "ключ" };
        var window = usage.Window switch { "5h" => "5 ч", "daily" => "24 ч", "monthly" => "30 дней", _ => "7 дней" };
        return $"В /status — {source}, {window}, осталось {decimal.Round(left, 0, MidpointRounding.ToEven)}%. Шкала $100 условная. Учитывайте процент и дату сброса.";
    }

    public async Task<DesktopSetupResult> VerifyAsync(DesktopSetupRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var connection = ParseConnection(request);
            var apiKey = ResolveKey(request);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var usage = await codexLbClient.GetUsageAsync(connection.BaseUri, apiKey, timeout.Token);
            try
            {
                var models = await codexLbClient.GetVisibleCodexModelsAsync(connection, apiKey, timeout.Token);
                var astra = models.Contains("gpt-6.3-astra") ? "GPT-6.3 Astra доступна в каталоге." : "В каталоге для этого ключа GPT-6.3 Astra отсутствует среди доступных моделей.";
                var native = await codexLbClient.ReadNativeUsageAsync(connection, apiKey, usage, cancellationToken);
                var status = DescribeNativeUsage(native);
                return new DesktopSetupResult(true, false, false, false, true, $"Подключение проверено. Доступных моделей Codex: {models.Count}. {astra} {status}") { NativeUsageAvailable = native is not null };
            }
            catch (Exception error) when (IsCatalogError(error, cancellationToken))
            {
                var catalogError = error switch
                {
                    HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } => "Сервер отклонил этот ключ для каталога моделей Codex.",
                    HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed } => "Сервер не предоставляет каталог /backend-api/codex/models.",
                    JsonException or InvalidDataException => "Сервер вернул каталог в формате, который Codex не поддерживает.",
                    _ => "Не удалось получить каталог моделей Codex. Проверьте адрес сервера и повторите попытку."
                };
                return Failure(new DesktopSetupException($"Ключ принят, лимиты доступны. {catalogError}", error), "ReadModelCatalog") with { ConnectionVerified = true };
            }
        }
        catch (Exception error)
        {
            return Failure(error);
        }
    }

    public async Task<DesktopSetupResult> CloseBlockingProcessesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Run(() => WindowsCodexProcessCloser.CloseAsync(processChecker, cancellationToken), cancellationToken);
            return new DesktopSetupResult(true, false, false, false, false, "Процессы ChatGPT Desktop и Codex закрыты.");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return Failure(error);
        }
    }

    public async Task<DesktopSetupResult> UpdateModelCatalogAsync(bool replaceLocalCatalog, CancellationToken cancellationToken)
    {
        var stage = "Preflight";
        if (!await mutation.WaitAsync(0, cancellationToken))
        {
            return new DesktopSetupResult(false, false, false, false, false, "Другая операция настройки ещё выполняется. Дождитесь её завершения.");
        }

        try
        {
            EnsureDesktopClosed(true);
            stage = "WriteModelCatalog";
            LunaPrivateProfile.RejectLinks(paths.WorkingDirectory);
            Directory.CreateDirectory(paths.WorkingDirectory);
            await using var operationLock = AcquireLock();
            ValidateMainTargets();
            if (lifecycleJournal.Exists)
            {
                throw new DesktopSetupException("Завершите предыдущее действие настройки перед обновлением каталога моделей.");
            }

            var provider = ReadProvider();
            if (!provider.IsConfigured)
            {
                throw new DesktopSetupException("Сначала установите пользовательского провайдера.");
            }

            if (!provider.NeedsCatalogUpgrade)
            {
                return new DesktopSetupResult(true, false, false, false, false, "Каталог моделей уже настроен.");
            }

            if (provider.HasLocalCatalogOverride && !replaceLocalCatalog)
            {
                throw new DesktopSetupException("Обнаружен локальный каталог моделей. Снова нажмите «Обновить каталог моделей», чтобы переключиться на каталог провайдера.");
            }

            var apiKey = ReadMainKey();
            if (!IsUsableKey(apiKey))
            {
                throw new DesktopSetupException("Сначала сохраните API-ключ этого провайдера.");
            }

            var connection = new CodexLbConnection(provider.BaseUrl!);
            var configurator = new CodexConfigurator(null, null, processChecker);
            try
            {
                await EnsureCatalogUsableAsync(connection, apiKey!, cancellationToken);
            }
            catch (Exception error) when (IsCatalogError(error, cancellationToken))
            {
                var message = "Каталог провайдера недоступен или не содержит доступных моделей.";
                if (provider.HasManagedCatalogUrl && !provider.HasLocalCatalogOverride)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    configurator.UseBundledModelCatalog(paths.CodexHome);
                    message += " Встроенный список восстановлен. Полностью закройте и снова откройте ChatGPT Desktop.";
                }

                return Failure(new DesktopSetupException(message, error), "ReadModelCatalog");
            }

            cancellationToken.ThrowIfCancellationRequested();
            configurator.UpdateModelCatalog(paths.CodexHome, replaceLocalCatalog);
            return new DesktopSetupResult(true, false, false, false, false, "Каталог моделей настроен. Откройте ChatGPT Desktop и проверьте список моделей.");
        }
        catch (Exception error)
        {
            return Failure(error, stage, allowDesktopClose: stage == "Preflight");
        }
        finally
        {
            mutation.Release();
        }
    }

    public Task<DesktopSetupResult> ApplyAsync(DesktopSetupRequest request, CancellationToken cancellationToken)
    {
        return MutateAsync(request, true, cancellationToken);
    }

    public Task<DesktopSetupResult> InstallPluginAsync(DesktopSetupRequest request, CancellationToken cancellationToken)
    {
        return MutateAsync(request, false, cancellationToken);
    }

    public Task<DesktopSetupResult> SaveKeyAsync(DesktopSetupRequest request, CancellationToken cancellationToken)
    {
        return ChangeLifecycleAsync(DesktopLifecycleAction.SaveKey, request, cancellationToken);
    }

    public Task<DesktopSetupResult> RemovePluginAsync(CancellationToken cancellationToken)
    {
        return ChangeLifecycleAsync(DesktopLifecycleAction.RemovePlugin, null, cancellationToken);
    }

    public Task<DesktopSetupResult> UseOpenAiAsync(CancellationToken cancellationToken)
    {
        return ChangeLifecycleAsync(DesktopLifecycleAction.UseOpenAi, null, cancellationToken);
    }

    public Task<DesktopSetupResult> EnableProviderAsync(CancellationToken cancellationToken)
    {
        return ChangeLifecycleAsync(DesktopLifecycleAction.EnableProvider, null, cancellationToken);
    }

    public Task<DesktopSetupResult> ResetAsync(CancellationToken cancellationToken)
    {
        return ChangeLifecycleAsync(DesktopLifecycleAction.FullCleanup, null, cancellationToken);
    }

    public Task<DesktopSetupResult> InstallTrayAsync(bool autoStart, CancellationToken cancellationToken)
    {
        return ChangeTrayAsync(async () =>
        {
            if (!ReadProvider().HasSavedKey && !privateProfile.ReadState().HasSavedKey)
            {
                throw new DesktopSetupException("Сначала сохраните ключ провайдера, затем установите индикатор.");
            }

            await providerLimitsTrayInstallation.InstallAsync(applicationSource(), applicationVersion, autoStart, cancellationToken);
        }, "Индикатор лимитов установлен.", cancellationToken);
    }

    public async Task<DesktopSetupResult?> RememberSetupForTrayAsync(CancellationToken cancellationToken)
    {
        var source = applicationSource();
        if (!providerLimitsTrayInstallation.HasInstallation || lifecycleJournal.Exists ||
            string.Equals(Path.GetFileNameWithoutExtension(source), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return await ChangeTrayAsync(() => providerLimitsTrayInstallation.RememberSetupAsync(source, applicationVersion, cancellationToken), string.Empty, cancellationToken);
    }

    public Task<DesktopSetupResult> SetTrayAutoStartAsync(bool enabled, CancellationToken cancellationToken)
    {
        return ChangeTrayAsync(() =>
        {
            providerLimitsTrayInstallation.SetAutoStart(enabled);
            return Task.CompletedTask;
        }, enabled ? "Автозапуск индикатора включён." : "Автозапуск индикатора отключён.", cancellationToken);
    }

    public Task<DesktopSetupResult> RemoveTrayAsync(CancellationToken cancellationToken)
    {
        return ChangeTrayAsync(() => providerLimitsTrayInstallation.RemoveAsync(cancellationToken), "Индикатор лимитов удалён.", cancellationToken);
    }

    private async Task<DesktopSetupResult> ChangeTrayAsync(Func<Task> operation, string message, CancellationToken cancellationToken)
    {
        if (!await mutation.WaitAsync(0, cancellationToken))
        {
            return new DesktopSetupResult(false, false, false, false, false, "Другая операция настройки ещё выполняется. Дождитесь её завершения.");
        }

        try
        {
            LunaPrivateProfile.RejectLinks(paths.WorkingDirectory);
            Directory.CreateDirectory(paths.WorkingDirectory);
            await using var operationLock = AcquireLock();
            if (lifecycleJournal.Exists && lifecycleJournal.Read().Action is DesktopLifecycleAction.FullCleanup or DesktopLifecycleAction.LegacyReset)
            {
                throw new DesktopSetupException("Завершите полную очистку перед изменением индикатора.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            await operation();
            return new DesktopSetupResult(true, false, false, false, false, message);
        }
        catch (Exception error)
        {
            return Failure(error);
        }
        finally
        {
            mutation.Release();
        }
    }

    private async Task<DesktopSetupResult> ChangeLifecycleAsync(DesktopLifecycleAction action, DesktopSetupRequest? request, CancellationToken cancellationToken)
    {
        var operation = action.ToString();
        var stage = "Preflight";
        DesktopSetupResult? logoutWarning = null;
        var profileApplied = false;
        var verified = false;
        if (!await mutation.WaitAsync(0, cancellationToken))
        {
            return new DesktopSetupResult(false, false, false, false, false, "Другая операция настройки ещё выполняется. Дождитесь её завершения.");
        }

        try
        {
            if (action == DesktopLifecycleAction.RemovePlugin && IsDesktopRunning())
            {
                return await RemoveLivePluginAsync(cancellationToken);
            }

            EnsureDesktopClosedForLifecycle(action);
            var desktop = await desktopLocator.LocateAsync(cancellationToken);
            LunaPrivateProfile.RejectLinks(paths.WorkingDirectory);
            Directory.CreateDirectory(paths.WorkingDirectory);
            await using var operationLock = AcquireLock();
            EnsureDesktopClosedForLifecycle(action);
            stage = "ResumePreviousAction";
            var previousLogoutError = await CompletePendingAsync(desktop, cancellationToken);
            if (previousLogoutError is not null)
            {
                if (action == DesktopLifecycleAction.FullCleanup)
                {
                    return CleanupWithManualLogout(previousLogoutError, stage, operation);
                }

                logoutWarning = Failure(previousLogoutError, stage, operation);
            }
            stage = "CleanUnusedPackages";
            pluginPackage.CleanupUnusedPackages();
            if (action == DesktopLifecycleAction.FullCleanup && desktop is null)
            {
                throw new DesktopSetupException("Для полной очистки требуется ChatGPT Desktop. Установите приложение и повторите действие.");
            }

            stage = "PrepareAction";
            if (action == DesktopLifecycleAction.SaveKey)
            {
                var connection = ParseConnection(request!);
                var apiKey = ResolveKey(request!);
                privateProfile.Validate();
                var provider = ReadProvider();
                var syncProviderKey = provider.IsConfigured && SameEndpoint(provider.BaseUrl, connection.BaseUri.AbsoluteUri);
                ValidateMainTargets();
                stage = "VerifyConnection";
                await VerifyConnectionAsync(connection, apiKey, cancellationToken);
                verified = true;
                EnsureDesktopClosedForLifecycle(action);
                stage = "SaveKey";
                lifecycleJournal.Begin(action, syncProviderKey);
                privateProfile.Save(connection.BaseUri.AbsoluteUri.TrimEnd('/'), apiKey);
                profileApplied = true;
                lifecycleJournal.MarkKeyCommitted();
            }
            else
            {
                if (action == DesktopLifecycleAction.EnableProvider)
                {
                    var provider = ReadProvider();
                    if (!provider.IsConfigured || !provider.HasSavedKey)
                    {
                        throw new DesktopSetupException("Сначала сохраните адрес и ключ пользовательского провайдера.");
                    }

                    new CodexConfigEditor().ActivateProvider(File.ReadAllText(Path.Combine(paths.CodexHome, "config.toml")));
                }

                lifecycleJournal.Begin(action, false);
            }

            stage = "CompleteAction";
            var logoutError = await CompletePendingAsync(desktop, cancellationToken);
            if (logoutError is not null)
            {
                return CleanupWithManualLogout(logoutError, stage, operation);
            }

            var message = action switch
            {
                DesktopLifecycleAction.SaveKey => "Ключ сохранён для указанного сервера.",
                DesktopLifecycleAction.RemovePlugin => "Плагин лимитов удалён.",
                DesktopLifecycleAction.UseOpenAi => "Пользовательский провайдер отключён. Используется штатный OpenAI. Адрес и ключ сохранены.",
                DesktopLifecycleAction.EnableProvider => "Пользовательский провайдер включён. Используются сохранённые адрес и ключ.",
                _ => "Полная очистка завершена. Включён штатный провайдер OpenAI, выполнен выход из аккаунта Desktop."
            };
            return WithLogoutWarning(new DesktopSetupResult(true, false, profileApplied, false, verified, message), logoutWarning);
        }
        catch (Exception error)
        {
            var failure = Failure(error, stage, operation, allowDesktopClose: stage == "Preflight");
            var message = profileApplied ? "Ключ сохранён для указанного сервера. Завершение операции не удалось. Повторите сохранение ключа. " + failure.Message : failure.Message;
            return WithLogoutWarning(failure with
            {
                PrivateProfileApplied = profileApplied,
                ConnectionVerified = verified,
                Message = message
            }, logoutWarning);
        }
        finally
        {
            mutation.Release();
        }
    }

    private async Task<DesktopSetupResult> MutateAsync(DesktopSetupRequest request, bool applyProvider, CancellationToken cancellationToken)
    {
        var operation = applyProvider ? "InstallProvider" : "InstallPlugin";
        var stage = "Preflight";
        DesktopSetupResult? logoutWarning = null;
        var providerApplied = false;
        var profileApplied = false;
        var pluginInstalled = false;
        var verified = false;
        if (!await mutation.WaitAsync(0, cancellationToken))
        {
            return new DesktopSetupResult(false, false, false, false, false, "Другая операция настройки ещё выполняется. Дождитесь её завершения.");
        }

        try
        {
            if (!applyProvider && IsDesktopRunning())
            {
                return await InstallLivePluginAsync(request, cancellationToken);
            }

            EnsureDesktopClosed(applyProvider);
            var desktop = await desktopLocator.LocateAsync(cancellationToken) ?? throw new DesktopSetupException("ChatGPT Desktop не найден. Установите приложение для Windows и повторите настройку.");
            var connection = ParseConnection(request);
            LunaPrivateProfile.RejectLinks(paths.WorkingDirectory);
            Directory.CreateDirectory(paths.WorkingDirectory);
            await using var operationLock = AcquireLock();
            EnsureDesktopClosed(applyProvider);
            if (lifecycleJournal.Exists)
            {
                stage = "ResumePreviousAction";
                var logoutError = await CompletePendingAsync(desktop, cancellationToken);
                if (logoutError is not null)
                {
                    logoutWarning = Failure(logoutError, stage, operation);
                }
            }

            stage = "RecoverPlugin";
            pluginPackage.RecoverPending();
            pluginPackage.CleanupUnusedPackages();
            stage = "VerifyConnection";
            var apiKey = ResolveKey(request);
            var usage = await VerifyConnectionAsync(connection, apiKey, cancellationToken);
            var reading = applyProvider ? await codexLbClient.ReadNativeUsageAsync(connection, apiKey, usage, cancellationToken) : null;
            var native = reading is not null;
            verified = true;
            if (applyProvider && request.NativeUsageOnly)
            {
                if (!native || !request.ReuseSavedKey || ReadMainKey() != apiKey)
                {
                    return new DesktopSetupResult(false, false, false, false, true, "Для сохранённого ключа не удалось подтвердить остаток для /status. Настройки не изменены.");
                }

                stage = "WriteProvider";
                EnsureDesktopClosed(true);
                cancellationToken.ThrowIfCancellationRequested();
                new CodexConfigurator(null, null, processChecker).EnableNativeUsage(paths.CodexHome, connection);
                return new DesktopSetupResult(true, true, false, false, true, "Лимит подключён. " + DescribeNativeUsage(reading));
            }

            stage = "ValidateTargets";
            var installPlugin = !applyProvider || request.InstallPlugin;
            var syncProfile = installPlugin || (applyProvider && request.InstallTray) || Directory.Exists(paths.PrivateProfileHome);
            if (syncProfile)
            {
                privateProfile.Validate();
            }

            if (installPlugin)
            {
                pluginPackage.ReadVersion();
                pluginPackage.ValidateExistingSource();
            }

            EnsureDesktopClosed(applyProvider);
            cancellationToken.ThrowIfCancellationRequested();
            var usesBundledCatalog = false;
            if (applyProvider)
            {
                try
                {
                    await EnsureCatalogUsableAsync(connection, apiKey, cancellationToken);
                }
                catch (Exception error) when (IsCatalogError(error, cancellationToken))
                {
                    usesBundledCatalog = true;
                }

                stage = "WriteProvider";
                cancellationToken.ThrowIfCancellationRequested();
                new CodexConfigurator(null, null, processChecker).Configure(paths.CodexHome, connection.CodexBaseUri, apiKey, activate: request.ActivateProvider, configureModelCatalog: !usesBundledCatalog, configureNativeUsage: native);
                providerApplied = true;
            }

            if (syncProfile)
            {
                stage = "SaveLimitsProfile";
                privateProfile.Save(connection.BaseUri.AbsoluteUri.TrimEnd('/'), apiKey);
                profileApplied = true;
            }

            if (installPlugin)
            {
                EnsureDesktopClosed(applyProvider);
                stage = "InstallPlugin";
                await pluginPackage.InstallAsync(desktop, cancellationToken);
                pluginInstalled = true;
            }

            if (applyProvider && request.InstallTray)
            {
                stage = "InstallTray";
                await providerLimitsTrayInstallation.InstallAsync(applicationSource(), applicationVersion, request.AutoStartTray, cancellationToken);
            }

            var message = applyProvider ? "Настройки провайдера сохранены. Запустите Desktop для их применения." : "Плагин лимитов установлен.";
            if (applyProvider && pluginInstalled)
            {
                message = "Настройки провайдера сохранены, плагин лимитов установлен. Запустите Desktop для применения настроек.";
            }

            if (native)
            {
                message += " " + DescribeNativeUsage(reading);
            }

            if (usesBundledCatalog)
            {
                message += " Каталог сервера не подтверждён.";
            }

            return WithLogoutWarning(new DesktopSetupResult(true, providerApplied, profileApplied, pluginInstalled, verified, message), logoutWarning);
        }
        catch (Exception error)
        {
            var completed = new List<string>();
            if (providerApplied)
            {
                completed.Add("Настройки провайдера сохранены.");
            }

            if (profileApplied)
            {
                completed.Add("Настройки просмотра лимитов сохранены.");
            }

            var failure = Failure(error, stage, operation, allowDesktopClose: stage == "Preflight");
            completed.Add(failure.Message);
            return WithLogoutWarning(failure with
            {
                ProviderApplied = providerApplied,
                PrivateProfileApplied = profileApplied,
                PluginInstalled = pluginInstalled,
                ConnectionVerified = verified,
                Message = string.Join(" ", completed)
            }, logoutWarning);
        }
        finally
        {
            mutation.Release();
        }
    }

    private async Task<DesktopSetupResult> InstallLivePluginAsync(DesktopSetupRequest request, CancellationToken cancellationToken)
    {
        var profileApplied = false;
        var verified = false;
        try
        {
            ValidateLivePluginRecovery(false);
            var desktop = await desktopLocator.LocateAsync(cancellationToken) ?? throw new DesktopSetupException("ChatGPT Desktop не найден. Установите приложение для Windows и повторите настройку.");
            LunaPrivateProfile.RejectLinks(paths.WorkingDirectory);
            Directory.CreateDirectory(paths.WorkingDirectory);
            await using var operationLock = AcquireLock();
            ValidateLivePluginRecovery(false);
            privateProfile.RecoverPendingForLiveInstallation();
            var profile = privateProfile.ReadState();
            CodexLbConnection connection;
            string apiKey;
            if (profile.HasSavedKey && profile.BaseUrl is not null)
            {
                connection = new CodexLbConnection(profile.BaseUrl);
                apiKey = privateProfile.ReadKey()!;
            }
            else
            {
                if (profile.HasSavedKey || profile.BaseUrl is not null)
                {
                    throw new DesktopSetupException("Сохранение настроек лимитов не завершено. Закройте ChatGPT Desktop и повторите сохранение ключа.");
                }

                connection = ParseConnection(request);
                apiKey = ResolveKey(request);
            }

            pluginPackage.ReadVersion();
            pluginPackage.ValidateExistingSource();
            await VerifyConnectionAsync(connection, apiKey, cancellationToken);
            verified = true;
            if (!profile.HasSavedKey)
            {
                privateProfile.CreateForLiveInstallation(connection.BaseUri.AbsoluteUri.TrimEnd('/'), apiKey);
                profileApplied = true;
            }

            cancellationToken.ThrowIfCancellationRequested();
            await pluginPackage.InstallLiveAsync(desktop, cancellationToken);
            return new DesktopSetupResult(true, false, profileApplied, true, true, "Плагин лимитов установлен.");
        }
        catch (Exception error)
        {
            return Failure(error, allowDesktopClose: !profileApplied) with { PrivateProfileApplied = profileApplied, ConnectionVerified = verified };
        }
    }

    private async Task<DesktopSetupResult> RemoveLivePluginAsync(CancellationToken cancellationToken)
    {
        try
        {
            ValidateLivePluginRecovery(true);
            var desktop = await desktopLocator.LocateAsync(cancellationToken) ?? throw new DesktopSetupException("ChatGPT Desktop не найден. Установите приложение для Windows и повторите действие.");
            LunaPrivateProfile.RejectLinks(paths.WorkingDirectory);
            Directory.CreateDirectory(paths.WorkingDirectory);
            await using var operationLock = AcquireLock();
            ValidateLivePluginRecovery(true);
            privateProfile.RecoverPendingForLiveInstallation();
            if (!lifecycleJournal.Exists)
            {
                lifecycleJournal.Begin(DesktopLifecycleAction.RemovePlugin, false);
            }

            await pluginPackage.RemoveCommandPluginLiveAsync(desktop, cancellationToken);
            await pluginPackage.RemoveLiveAsync(desktop, cancellationToken);
            lifecycleJournal.Complete();
            return new DesktopSetupResult(true, false, false, false, false, "Плагин лимитов удалён.");
        }
        catch (Exception error)
        {
            return Failure(error, allowDesktopClose: true);
        }
    }

    private void ValidateLivePluginRecovery(bool allowPendingRemoval)
    {
        if (lifecycleJournal.Exists && (!allowPendingRemoval || lifecycleJournal.Read().Action != DesktopLifecycleAction.RemovePlugin) || pluginPackage.HasPendingRecovery)
        {
            throw new DesktopSetupException("Предыдущее изменение настроек не завершено. Закройте ChatGPT Desktop и повторите нужное действие.") { RequiresDesktopClosed = true };
        }

        privateProfile.ValidateLiveRecovery();
    }

    private FileStream AcquireLock()
    {
        try
        {
            return new FileStream(Path.Combine(paths.WorkingDirectory, "setup.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error)
        {
            throw new DesktopSetupException("Другое окно приложения уже применяет настройки. Дождитесь завершения операции и повторите попытку.", error);
        }
    }

    private DesktopSetupResult CleanupWithManualLogout(DesktopSetupException error, string stage, string operation)
    {
        var failure = Failure(error, stage, operation);
        return failure with { Message = "Настройки провайдера и лимитов удалены. " + failure.Message, RequiresManualLogout = true };
    }

    private async Task<DesktopSetupException?> CompletePendingAsync(DesktopInstallation? desktop, CancellationToken cancellationToken)
    {
        if (!lifecycleJournal.Exists)
        {
            return null;
        }

        DesktopSetupException? logoutError = null;
        var intent = lifecycleJournal.Read();
        EnsureDesktopClosedForLifecycle(intent.Action);
        ValidateMainTargets();
        if (intent.Action == DesktopLifecycleAction.SaveKey)
        {
            privateProfile.RecoverPending();
            var profile = privateProfile.ReadState();
            var provider = ReadProvider();
            if (intent.KeyCommitted && intent.SyncProviderKey && profile.HasSavedKey && provider.IsConfigured && SameEndpoint(provider.BaseUrl, profile.BaseUrl))
            {
                new CodexConfigurator(null, null, processChecker).SaveApiKey(paths.CodexHome, privateProfile.ReadKey()!);
            }
        }
        else if (intent.Action == DesktopLifecycleAction.UseOpenAi)
        {
            pluginPackage.RecoverPendingForReset();
            new CodexConfigurator(null, null, processChecker).UseOpenAi(paths.CodexHome);
        }
        else if (intent.Action == DesktopLifecycleAction.EnableProvider)
        {
            new CodexConfigurator(null, null, processChecker).ActivateProvider(paths.CodexHome);
        }
        else if (intent.Action == DesktopLifecycleAction.RemovePlugin)
        {
            pluginPackage.RecoverPendingForReset();
            await RemovePluginsAsync(desktop, cancellationToken);
        }
        else
        {
            logoutError = await CompleteResetAsync(desktop, intent.Action == DesktopLifecycleAction.FullCleanup, cancellationToken);
        }

        lifecycleJournal.Complete();
        return logoutError;
    }

    private async Task<DesktopSetupException?> CompleteResetAsync(DesktopInstallation? desktop, bool logout, CancellationToken cancellationToken)
    {
        if (logout && desktop is null)
        {
            throw new DesktopSetupException("Для полной очистки требуется ChatGPT Desktop. Установите приложение и повторите действие.");
        }

        pluginPackage.RecoverPendingForReset();
        privateProfile.RecoverPending();
        privateProfile.Validate();
        try
        {
            var configPath = Path.Combine(paths.CodexHome, "config.toml");
            var envPath = Path.Combine(paths.CodexHome, ".env");
            new CodexConfigEditor().ResetToOpenAi(File.Exists(configPath) ? File.ReadAllText(configPath) : string.Empty);
            codexEnvEditor.RemoveApiKey(File.Exists(envPath) ? File.ReadAllText(envPath) : string.Empty);
        }
        catch (FormatException error)
        {
            throw new DesktopSetupException("Не удалось подготовить удаление настроек. Обратитесь за помощью.", error);
        }

        cancellationToken.ThrowIfCancellationRequested();
        await providerLimitsTrayInstallation.RemoveAsync(cancellationToken);
        await RemovePluginsAsync(desktop, cancellationToken);
        EnsureDesktopClosedForLifecycle(DesktopLifecycleAction.FullCleanup);
        new CodexConfigurator(null, null, processChecker).ResetToOpenAi(paths.CodexHome);
        privateProfile.Remove();
        if (!logout)
        {
            return null;
        }

        EnsureDesktopClosedForLifecycle(DesktopLifecycleAction.FullCleanup);
        LunaPrivateProfile.RejectLinks(Path.Combine(paths.CodexHome, "auth.json"));
        var environment = new Dictionary<string, string>
        {
            ["CODEX_HOME"] = paths.CodexHome,
            ["CODEX_API_KEY"] = "",
            ["OPENAI_API_KEY"] = "",
            ["CODEX_ACCESS_TOKEN"] = "",
            ["CODEXLB_API_KEY"] = ""
        };
        ProcessResult result;
        try
        {
            result = await processRunner.RunAsync(desktop!.CliPath, ["logout"], paths.WorkingDirectory, environment, TimeSpan.FromSeconds(60), cancellationToken);
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 5)
        {
            return new DesktopSetupException("Windows запретила запуск Codex CLI (код 5). Выйдите из аккаунта вручную через меню ChatGPT Desktop.", error);
        }

        if (result.ExitCode != 0)
        {
            throw new DesktopSetupException("Настройки очищены. Выход из аккаунта Desktop не завершён. Повторите полную очистку.", exitCode: result.ExitCode);
        }

        return null;
    }

    private async Task RemovePluginsAsync(DesktopInstallation? desktop, CancellationToken cancellationToken)
    {
        var marker = Path.Combine(paths.UserProfile, "plugins", CodexPluginInstaller.PluginName, ".opencode-et-proxy-plugin.json");
        var legacyPresent = File.Exists(marker);
        if (legacyPresent && desktop is null)
        {
            throw new DesktopSetupException("Не удалось удалить прежний плагин лимитов. Установите ChatGPT Desktop и повторите удаление настроек.");
        }

        if (!legacyPresent && ReadPluginIds().Any(id => id.StartsWith(CodexPluginInstaller.PluginName + "@", StringComparison.Ordinal)))
        {
            throw new DesktopSetupException("Не удалось проверить прежний плагин лимитов. Обратитесь за помощью перед удалением настроек.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        await pluginPackage.RemoveAsync(desktop, cancellationToken);
        if (legacyPresent)
        {
            EnsureDesktopClosedForLifecycle(DesktopLifecycleAction.RemovePlugin);
            await new CodexPluginInstaller(paths.UserProfile, null, processRunner, [desktop!.CliPath], new CodexHookTruster()).RemoveForResetAsync(paths.CodexHome, cancellationToken);
        }

    }

    private void ValidateMainTargets()
    {
        LunaPrivateProfile.RejectLinks(paths.CodexHome);
        foreach (var file in new[] { "config.toml", ".env", ".opencode-luna-proxy-codex", ".OpencodeEtProxy-codex" })
        {
            LunaPrivateProfile.RejectLinks(Path.Combine(paths.CodexHome, file));
        }
    }

    private bool HasLimitsPlugin()
    {
        try
        {
            var path = Path.Combine(paths.CodexHome, "config.toml");
            var config = File.Exists(path) ? Toml.ToModel(File.ReadAllText(path).TrimStart('\uFEFF')) : new TomlTable();
            var ownMarketplace = config.TryGetValue("marketplaces", out var value) && value is TomlTable marketplaces && (marketplaces.ContainsKey(CustomProviderLimits.MarketplaceName) || marketplaces.ContainsKey(CustomProviderLimits.LegacyMarketplaceName));
            var removalPending = lifecycleJournal.Exists && lifecycleJournal.Read().Action == DesktopLifecycleAction.RemovePlugin;
            var commandFilesPresent = File.Exists(Path.Combine(paths.UserProfile, "plugins", CodexPluginInstaller.PluginName, ".opencode-et-proxy-plugin.json")) && !pluginPackage.HasDeferredCommandCleanup;
            return ownMarketplace || removalPending || pluginPackage.HasPendingRecovery || commandFilesPresent || ReadPluginIds().Any(id => id is CustomProviderLimits.PluginId or CustomProviderLimits.LegacyPluginId || id.StartsWith(CodexPluginInstaller.PluginName + "@", StringComparison.Ordinal));
        }
        catch
        {
            return true;
        }
    }

    private bool IsNativeProviderActive()
    {
        var path = Path.Combine(paths.CodexHome, "config.toml");
        var config = File.Exists(path) ? Toml.ToModel(File.ReadAllText(path).TrimStart('\uFEFF')) : new TomlTable();
        return !config.TryGetValue("model_provider", out var selected) || selected is "openai";
    }

    private bool HasPendingNativeSelection()
    {
        try
        {
            return lifecycleJournal.Exists && lifecycleJournal.Read().Action == DesktopLifecycleAction.UseOpenAi;
        }
        catch
        {
            return false;
        }
    }

    private bool HasCustomSetup(ProviderSetupState provider, PrivateProfileSetupState profile)
    {
        if (provider.IsConfigured || provider.IsActive || provider.HasSavedKey || profile.Exists || lifecycleJournal.Exists || pluginPackage.HasPendingRecovery || pluginPackage.HasDeferredCacheCleanup || privateProfile.HasPendingRecovery || File.Exists(Path.Combine(paths.UserProfile, "plugins", CodexPluginInstaller.PluginName, ".opencode-et-proxy-plugin.json")))
        {
            return true;
        }

        try
        {
            if (ReadMainKey() is not null)
            {
                return true;
            }

            if (ReadPluginIds().Any(id => id is CustomProviderLimits.PluginId or CustomProviderLimits.LegacyPluginId || id.StartsWith(CodexPluginInstaller.PluginName + "@", StringComparison.Ordinal)))
            {
                return true;
            }

            var configPath = Path.Combine(paths.CodexHome, "config.toml");
            var config = File.Exists(configPath) ? Toml.ToModel(File.ReadAllText(configPath).TrimStart('\uFEFF')) : new TomlTable();
            var ownProvider = config.TryGetValue("model_providers", out var value) && value is TomlTable providers && providers.ContainsKey("codex-lb");
            var ownMarketplace = config.TryGetValue("marketplaces", out value) && value is TomlTable marketplaces && (marketplaces.ContainsKey(CustomProviderLimits.MarketplaceName) || marketplaces.ContainsKey(CustomProviderLimits.LegacyMarketplaceName));
            var recoveryFiles = new[] { ".opencode-luna-proxy-codex", ".OpencodeEtProxy-codex" }.SelectMany(directory => new[] { "state.json", "config.original", "env.original" }.Select(file => Path.Combine(paths.CodexHome, directory, file)));
            return ownProvider || ownMarketplace || recoveryFiles.Any(File.Exists);
        }
        catch
        {
            return true;
        }
    }

    private IEnumerable<string> ReadPluginIds()
    {
        var configPath = Path.Combine(paths.CodexHome, "config.toml");
        var config = File.Exists(configPath) ? Toml.ToModel(File.ReadAllText(configPath).TrimStart('\uFEFF')) : new TomlTable();
        return config.TryGetValue("plugins", out var value) && value is TomlTable plugins ? plugins.Keys : [];
    }

    private async Task<CodexLbUsage> VerifyConnectionAsync(CodexLbConnection connection, string apiKey, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        return await codexLbClient.GetUsageAsync(connection.BaseUri, apiKey, timeout.Token);
    }

    private async Task EnsureCatalogUsableAsync(CodexLbConnection connection, string apiKey, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        if ((await codexLbClient.GetVisibleCodexModelsAsync(connection, apiKey, timeout.Token)).Count == 0)
        {
            throw new InvalidDataException("The provider catalog has no visible API models.");
        }
    }

    private static bool IsCatalogError(Exception error, CancellationToken cancellationToken)
    {
        return error is HttpRequestException or JsonException or InvalidDataException or IOException ||
            error is OperationCanceledException && !cancellationToken.IsCancellationRequested;
    }

    private ProviderSetupState ReadProvider()
    {
        var configPath = Path.Combine(paths.CodexHome, "config.toml");
        if (!File.Exists(configPath))
        {
            return new ProviderSetupState(null, IsUsableKey(ReadMainKey()), false, false);
        }

        var table = Toml.ToModel(File.ReadAllText(configPath).TrimStart('\uFEFF'));
        var active = table.TryGetValue("model_provider", out var selected) && selected is "codex-lb";
        var configured = table.TryGetValue("model_providers", out var value) && value is TomlTable providers && providers.TryGetValue("codex-lb", out value) && value is TomlTable;
        var provider = configured ? (TomlTable)value! : null;
        var connection = provider?.TryGetValue("base_url", out var endpoint) == true && endpoint is string url ? new CodexLbConnection(url) : null;
        var hasLocalCatalog = table.TryGetValue("model_catalog_json", out var localCatalog) && localCatalog is string { Length: > 0 };
        var catalogUrl = provider?.TryGetValue("model_catalog_url", out var catalog) == true ? catalog as string : null;
        var hasManagedCatalog = connection is not null && string.Equals(catalogUrl, connection.CodexModelsUri.AbsoluteUri, StringComparison.Ordinal);
        var discoveryEnabled = table.TryGetValue("features", out var featureSettings) && featureSettings is TomlTable features &&
            features.TryGetValue("api_key_model_discovery", out var discovery) && discovery is true;
        return new ProviderSetupState(connection?.BaseUri.AbsoluteUri.TrimEnd('/'), IsUsableKey(ReadMainKey()), configured && connection is not null, active)
        {
            HasLocalCatalogOverride = hasLocalCatalog,
            HasManagedCatalogUrl = hasManagedCatalog,
            HasNativeUsage = connection is not null && provider?.TryGetValue("usage_url", out var usageUrl) == true &&
                Equals(usageUrl, connection.NativeUsageUri.AbsoluteUri),
            NeedsCatalogUpgrade = connection is not null &&
                (string.IsNullOrWhiteSpace(catalogUrl) || hasManagedCatalog && !hasLocalCatalog && !discoveryEnabled)
        };
    }

    private string? ReadMainKey()
    {
        var path = Path.Combine(paths.CodexHome, ".env");
        return File.Exists(path) ? codexEnvEditor.GetApiKey(File.ReadAllText(path)) : null;
    }

    private string ResolveKey(DesktopSetupRequest request)
    {
        var apiKey = request.ApiKey;
        if (string.IsNullOrEmpty(apiKey) && request.ReuseSavedKey)
        {
            var savedKey = ReadMainKey();
            var provider = ReadProvider();
            apiKey = savedKey;
            if (!IsUsableKey(savedKey) || !SameEndpoint(provider.BaseUrl, request.BaseUrl))
            {
                var profile = privateProfile.ReadState();
                if (!IsUsableKey(savedKey) || profile.HasSavedKey && SameEndpoint(profile.BaseUrl, request.BaseUrl))
                {
                    apiKey = privateProfile.ReadKey();
                }
            }
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new DesktopSetupException("Введите ключ провайдера или выберите сохранённый ключ.");
        }

        if (apiKey.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
        {
            throw new DesktopSetupException("Ключ содержит пробелы или управляющие символы. Проверьте введённое значение.");
        }

        return apiKey;
    }

    private string? ReadInstalledVersion()
    {
        try
        {
            var configPath = Path.Combine(paths.CodexHome, "config.toml");
            var config = File.Exists(configPath) ? Toml.ToModel(File.ReadAllText(configPath).TrimStart('\uFEFF')) : new TomlTable();
            if (!config.TryGetValue("plugins", out var plugins) || plugins is not TomlTable entries)
            {
                return null;
            }

            foreach (var registration in CustomProviderLimits.Registrations)
            {
                if (!entries.ContainsKey(registration.PluginName + "@" + registration.MarketplaceName))
                {
                    continue;
                }

                var root = Path.Combine(paths.CodexHome, "plugins", "cache", registration.MarketplaceName, registration.PluginName);
                if (!Directory.Exists(root))
                {
                    continue;
                }

                var versions = new List<string>();
                var selectedVersion = pluginPackage.ReadConfiguredVersion(registration.MarketplaceName);
                foreach (var directory in Directory.EnumerateDirectories(root))
                {
                    var path = Path.Combine(directory, "plugin.json");
                    if (!File.Exists(path))
                    {
                        path = Path.Combine(directory, ".codex-plugin", "plugin.json");
                    }

                    if (!File.Exists(path))
                    {
                        continue;
                    }

                    using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                    if (document.RootElement.GetProperty("name").GetString() == registration.PluginName && document.RootElement.GetProperty("version").GetString() is { } version && (selectedVersion is null || selectedVersion == version))
                    {
                        versions.Add(version);
                    }
                }

                var installed = versions.OrderByDescending(version => Version.TryParse(version.Split('-', '+')[0], out var parsed) ? parsed : new Version()).ThenByDescending(version => version, StringComparer.Ordinal).FirstOrDefault();
                if (installed is not null)
                {
                    return installed;
                }
            }

            return null;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return null;
        }
    }

    private bool IsDesktopRunning()
    {
        try
        {
            processChecker.EnsureStopped();
            return false;
        }
        catch
        {
            return true;
        }
    }

    private void EnsureDesktopClosed(bool applyProvider)
    {
        try
        {
            processChecker.EnsureStopped();
        }
        catch (CodexProcessException error) when (error.Running)
        {
            throw new DesktopSetupException(applyProvider ? "Не удалось сохранить настройки. Закройте ChatGPT Desktop и повторите сохранение." : "Не удалось установить плагин. Закройте ChatGPT Desktop и повторите установку.", error) { RequiresDesktopClosed = true };
        }
        catch (Exception error)
        {
            throw new DesktopSetupException("Не удалось проверить, закрыт ли ChatGPT Desktop. Повторите действие.", error);
        }
    }

    private void EnsureDesktopClosedForLifecycle(DesktopLifecycleAction action)
    {
        try
        {
            processChecker.EnsureStopped();
        }
        catch (CodexProcessException error) when (error.Running)
        {
            var message = action switch
            {
                DesktopLifecycleAction.SaveKey => "Не удалось сохранить ключ. Закройте ChatGPT Desktop и повторите сохранение.",
                DesktopLifecycleAction.UseOpenAi => "Не удалось отключить провайдера. Закройте ChatGPT Desktop и повторите действие.",
                DesktopLifecycleAction.EnableProvider => "Не удалось включить провайдера. Закройте ChatGPT Desktop и повторите действие.",
                DesktopLifecycleAction.RemovePlugin => "Не удалось удалить плагин. Закройте ChatGPT Desktop и повторите удаление.",
                _ => "Не удалось удалить настройки. Закройте ChatGPT Desktop и повторите удаление."
            };
            throw new DesktopSetupException(message, error) { RequiresDesktopClosed = true };
        }
        catch (Exception error)
        {
            throw new DesktopSetupException("Не удалось проверить, закрыт ли ChatGPT Desktop. Повторите действие.", error);
        }
    }

    private static CodexLbConnection ParseConnection(DesktopSetupRequest request)
    {
        try
        {
            return new CodexLbConnection(request.BaseUrl);
        }
        catch (ArgumentException)
        {
            throw new DesktopSetupException("Проверьте адрес сервера. Укажите защищённый адрес без ключа и дополнительных параметров.");
        }
    }

    private static DesktopSetupResult WithLogoutWarning(DesktopSetupResult result, DesktopSetupResult? warning)
    {
        if (warning is null)
        {
            return result;
        }

        return result with
        {
            RequiresManualLogout = true,
            Message = result.Message + "\n\n" + warning.Message,
            DiagnosticReport = string.Join(Environment.NewLine, new[] { warning.DiagnosticReport, result.DiagnosticReport }.Where(report => !string.IsNullOrEmpty(report)))
        };
    }

    private DesktopSetupResult Failure(Exception error, string? stage = null, [CallerMemberName] string operation = "", bool allowDesktopClose = false)
    {
        var message = error switch
        {
            DesktopSetupException setupError => setupError.Message,
            OperationCanceledException => "Операция отменена или сервер не ответил вовремя. Повторите попытку.",
            HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } => "Сервер отклонил ключ. Проверьте ключ и адрес сервера.",
            HttpRequestException => "Не удалось проверить подключение. Проверьте адрес, доступность сервера и повторите попытку.",
            UnauthorizedAccessException => "Нет доступа к файлам настройки. Проверьте права текущего пользователя и повторите действие.",
            _ => "Не удалось завершить настройку. Проверьте сохранённые данные. При необходимости обратитесь за помощью."
        };

        return new DesktopSetupResult(false, false, false, false, false, message)
        {
            DiagnosticReport = captureDiagnostics ? DesktopSetupDiagnostics.TryFormat(operation, stage, error) : null,
            RequiresDesktopClosed = allowDesktopClose && error is DesktopSetupException { RequiresDesktopClosed: true }
        };
    }

    private static bool IsUsableKey(string? apiKey)
    {
        return !string.IsNullOrWhiteSpace(apiKey) && !apiKey.Any(character => char.IsWhiteSpace(character) || char.IsControl(character));
    }

    private static bool SameEndpoint(string? left, string? right)
    {
        if (left is null || right is null)
        {
            return false;
        }

        return new CodexLbConnection(left).BaseUri == new CodexLbConnection(right).BaseUri;
    }
}
