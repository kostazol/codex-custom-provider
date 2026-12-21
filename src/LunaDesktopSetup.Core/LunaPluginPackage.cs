using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.Processes;
using OpencodeEtProxy.Storage;
using Tomlyn;
using Tomlyn.Model;

namespace LunaDesktopSetup.Core;

internal sealed class LunaPluginPackage
{
    private const string PluginId = CustomProviderLimits.PluginId;
    private const string ManifestPath = "marketplace/plugins/custom-provider-limits/plugin.json";
    private const string OwnershipFile = ".custom-provider-setup-package.json";
    private const string LegacyOwnershipFile = ".luna-desktop-setup-package.json";
    private readonly DesktopSetupPaths paths;
    private readonly IProcessRunner processRunner;
    private readonly Func<Stream> openPayload;
    private readonly string recoveryPath;
    private readonly string cacheCleanupPath;

    public LunaPluginPackage(DesktopSetupPaths paths, IProcessRunner processRunner, Func<Stream> openPayload)
    {
        this.paths = paths;
        this.processRunner = processRunner;
        this.openPayload = openPayload;
        recoveryPath = Path.Combine(paths.WorkingDirectory, "recovery", "plugin-install.json");
        cacheCleanupPath = Path.Combine(paths.WorkingDirectory, "recovery", "deferred-plugin-cache.json");
    }

    public bool HasPendingRecovery => File.Exists(recoveryPath);

    public bool HasDeferredCacheCleanup => File.Exists(cacheCleanupPath);

    public bool HasDeferredCommandCleanup => ReadDeferredCaches().Any(IsCommandPluginId);

    public string ReadVersion()
    {
        using var stream = openPayload();
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var entry = archive.Entries.SingleOrDefault(item => item.FullName.Replace('\\', '/') == ManifestPath) ?? throw InvalidPayload();
        using var manifestStream = entry.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var name = manifest.RootElement.GetProperty("name").GetString();
        var version = manifest.RootElement.GetProperty("version").GetString();
        if (name != "custom-provider-limits" || version is null || !Regex.IsMatch(version, "^[0-9]+\\.[0-9]+\\.[0-9]+(?:[-+][A-Za-z0-9.-]+)?$", RegexOptions.CultureInvariant))
        {
            throw InvalidPayload();
        }

        return version;
    }

    public void ValidateExistingSource()
    {
        foreach (var registration in CustomProviderLimits.Registrations)
        {
            ReadConfiguredVersion(registration.MarketplaceName);
        }
    }

    public string? ReadConfiguredVersion(string marketplaceName)
    {
        var pluginName = marketplaceName == CustomProviderLimits.MarketplaceName ? CustomProviderLimits.PluginName : CustomProviderLimits.LegacyPluginName;
        var root = ReadConfiguredSource(marketplaceName);
        if (root is null)
        {
            return null;
        }

        try
        {
            var catalogPath = Path.Combine(root, ".agents", "plugins", "marketplace.json");
            using var catalog = JsonDocument.Parse(File.ReadAllText(catalogPath));
            var plugins = catalog.RootElement.GetProperty("plugins");
            if (catalog.RootElement.GetProperty("name").GetString() != marketplaceName || plugins.GetArrayLength() != 1 || plugins[0].GetProperty("name").GetString() != pluginName)
            {
                throw ForeignSource();
            }

            var source = plugins[0].GetProperty("source");
            var relative = source.ValueKind == JsonValueKind.String ? source.GetString() : source.GetProperty("source").GetString() == "local" ? source.GetProperty("path").GetString() : null;
            if (relative is null)
            {
                throw ForeignSource();
            }

            var plugin = Path.GetFullPath(Path.Combine(root, relative));
            if (!plugin.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw ForeignSource();
            }

            var manifestPath = Path.Combine(plugin, "plugin.json");
            if (!File.Exists(manifestPath))
            {
                manifestPath = Path.Combine(plugin, ".codex-plugin", "plugin.json");
            }

            using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (manifest.RootElement.GetProperty("name").GetString() != pluginName)
            {
                throw ForeignSource();
            }

            return manifest.RootElement.GetProperty("version").GetString() ?? throw ForeignSource();
        }
        catch (Exception error) when (error is not DesktopSetupException)
        {
            throw ForeignSource();
        }
    }

    public async Task InstallAsync(DesktopInstallation installation, CancellationToken cancellationToken)
    {
        var version = ReadVersion();
        LunaPrivateProfile.RejectLinks(paths.PackageRoot);
        Directory.CreateDirectory(paths.PackageRoot);
        var destination = Path.Combine(paths.PackageRoot, version);
        var stage = Path.Combine(paths.PackageRoot, ".staging-" + Guid.NewGuid().ToString("N"));
        var backup = Path.Combine(paths.PackageRoot, ".previous-" + Guid.NewGuid().ToString("N"));
        var movedPrevious = false;
        var completed = false;
        var configPath = Path.Combine(paths.CodexHome, "config.toml");
        var originalConfig = File.Exists(configPath) ? File.ReadAllBytes(configPath) : null;
        var previousSource = ReadConfiguredSource();
        Directory.CreateDirectory(stage);
        try
        {
            await ExtractAsync(stage, cancellationToken);
            PrepareMarketplace(stage, destination);
            new AtomicFileWriter().Write(Path.Combine(stage, OwnershipFile), JsonSerializer.SerializeToUtf8Bytes(new { application = "CodexCustomProviderSetup", version }));
            if (Directory.Exists(destination))
            {
                LunaPrivateProfile.RejectLinks(destination);
                using var marker = JsonDocument.Parse(File.ReadAllText(FindOwnershipFile(destination)));
                if (marker.RootElement.GetProperty("application").GetString() is not ("CodexCustomProviderSetup" or "LunaDesktopSetup") || marker.RootElement.GetProperty("version").GetString() != version)
                {
                    throw new DesktopSetupException("Папка установки лимитов занята другими данными. Обратитесь за помощью перед повторной установкой.");
                }
            }

            var recoveryDirectory = Path.GetDirectoryName(recoveryPath)!;
            LunaPrivateProfile.RejectLinks(recoveryDirectory);
            new SecureStorage().EnsureProtectedDirectory(recoveryDirectory);
            var recovery = new PluginInstallRecovery(paths.CodexHome, originalConfig, destination, backup, Directory.Exists(destination));
            new AtomicFileWriter().Write(recoveryPath, JsonSerializer.SerializeToUtf8Bytes(recovery), true);
            if (recovery.HadPrevious)
            {
                Directory.Move(destination, backup);
                movedPrevious = true;
            }

            Directory.Move(stage, destination);
            var marketplace = Path.Combine(destination, "marketplace");
            if (previousSource is null || !string.Equals(ComparisonPath(previousSource), ComparisonPath(marketplace), StringComparison.OrdinalIgnoreCase))
            {
                if (previousSource is not null)
                {
                    await RunCliAsync(installation.CliPath, ["plugin", "marketplace", "remove", "custom-provider-local", "--json"], cancellationToken);
                }

                await RunCliAsync(installation.CliPath, ["plugin", "marketplace", "add", marketplace, "--json"], cancellationToken);
            }

            var installedVersion = await RunCliAsync(installation.CliPath, ["plugin", "add", PluginId, "--json"], cancellationToken);
            if (installedVersion != version)
            {
                throw new DesktopSetupException("Не удалось подтвердить обновлённую версию плагина лимитов. Повторите установку.");
            }

            await RemoveLegacyRegistrationAsync(installation, cancellationToken);
            File.Delete(recoveryPath);
            completed = true;
        }
        catch
        {
            RecoverPending();
            throw;
        }
        finally
        {
            if (Directory.Exists(stage))
            {
                DeleteOwnedDirectory(stage);
            }

            if (completed && movedPrevious && Directory.Exists(backup))
            {
                try
                {
                    DeleteOwnedDirectory(backup);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    public async Task InstallLiveAsync(DesktopInstallation installation, CancellationToken cancellationToken)
    {
        if (HasPendingRecovery)
        {
            throw new DesktopSetupException("Предыдущая установка плагина не завершена. Закройте ChatGPT Desktop и повторите установку.") { RequiresDesktopClosed = true };
        }

        var version = ReadVersion();
        LunaPrivateProfile.RejectLinks(paths.PackageRoot);
        Directory.CreateDirectory(paths.PackageRoot);
        var destination = Path.Combine(paths.PackageRoot, version);
        if (Directory.Exists(destination))
        {
            LunaPrivateProfile.RejectLinks(destination);
            using var marker = JsonDocument.Parse(File.ReadAllText(FindOwnershipFile(destination)));
            if (marker.RootElement.GetProperty("application").GetString() is not ("CodexCustomProviderSetup" or "LunaDesktopSetup") || marker.RootElement.GetProperty("version").GetString() != version)
            {
                throw new DesktopSetupException("Папка установки лимитов занята другими данными. Обратитесь за помощью перед повторной установкой.");
            }

            if (!HasCompletePackage(destination, version))
            {
                throw new DesktopSetupException("Установленный пакет лимитов повреждён или неполон. Закройте ChatGPT Desktop и повторите установку для восстановления пакета.") { RequiresDesktopClosed = true };
            }
        }
        else
        {
            var stage = Path.Combine(paths.PackageRoot, ".staging-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                await ExtractAsync(stage, cancellationToken);
                PrepareMarketplace(stage, destination);
                new AtomicFileWriter().Write(Path.Combine(stage, OwnershipFile), JsonSerializer.SerializeToUtf8Bytes(new { application = "CodexCustomProviderSetup", version }));
                Directory.Move(stage, destination);
            }
            finally
            {
                if (Directory.Exists(stage))
                {
                    DeleteOwnedDirectory(stage);
                }
            }
        }

        var marketplace = Path.Combine(destination, "marketplace");
        var previousSource = ReadConfiguredSource();
        var currentSource = previousSource is not null && string.Equals(ComparisonPath(previousSource), ComparisonPath(marketplace), StringComparison.OrdinalIgnoreCase);
        if (currentSource && HasInstalledVersion(version))
        {
            await RemoveLegacyRegistrationAsync(installation, cancellationToken);
            return;
        }

        if (!currentSource)
        {
            if (previousSource is not null)
            {
                await RunCliAsync(installation.CliPath, ["plugin", "marketplace", "remove", "custom-provider-local", "--json"], cancellationToken);
            }

            await RunCliAsync(installation.CliPath, ["plugin", "marketplace", "add", marketplace, "--json"], cancellationToken);
        }

        var installedVersion = await RunCliAsync(installation.CliPath, ["plugin", "add", PluginId, "--json"], cancellationToken);
        if (installedVersion != version)
        {
            throw new DesktopSetupException("Не удалось подтвердить обновлённую версию плагина лимитов. Повторите установку.");
        }

        await RemoveLegacyRegistrationAsync(installation, cancellationToken);
    }

    public void RecoverPending()
    {
        RecoverPending(true);
    }

    public void RecoverPendingForReset()
    {
        RecoverPending(false);
    }

    private void RecoverPending(bool restoreConfiguration)
    {
        if (!File.Exists(recoveryPath))
        {
            return;
        }

        var state = JsonSerializer.Deserialize<PluginInstallRecovery>(File.ReadAllBytes(recoveryPath));
        if (state is null || !string.Equals(state.CodexHome, paths.CodexHome, StringComparison.OrdinalIgnoreCase) || !string.Equals(Path.GetDirectoryName(state.Destination), paths.PackageRoot, StringComparison.OrdinalIgnoreCase) || !string.Equals(Path.GetDirectoryName(state.Backup), paths.PackageRoot, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(state.Backup).StartsWith(".previous-", StringComparison.Ordinal))
        {
            throw new DesktopSetupException("Не удалось восстановить предыдущую установку лимитов. Обратитесь за помощью перед повторной установкой.");
        }

        var restored = true;
        if (restoreConfiguration)
        {
            try
            {
                var configPath = Path.Combine(paths.CodexHome, "config.toml");
                if (state.OriginalConfig is null)
                {
                    File.Delete(configPath);
                }
                else
                {
                    new AtomicFileWriter().Write(configPath, state.OriginalConfig);
                }
            }
            catch
            {
                restored = false;
            }
        }

        try
        {
            if (state.HadPrevious && Directory.Exists(state.Backup))
            {
                if (Directory.Exists(state.Destination))
                {
                    DeleteOwnedDirectory(state.Destination);
                }

                Directory.Move(state.Backup, state.Destination);
            }
        }
        catch
        {
            restored = false;
        }

        if (!restored)
        {
            throw new DesktopSetupException("Установка лимитов не завершена. Данные для восстановления сохранены. Обратитесь за помощью.");
        }

        File.Delete(recoveryPath);
    }

    public async Task RemoveAsync(DesktopInstallation? installation, CancellationToken cancellationToken)
    {
        await RemoveRegistrationAsync(installation, cancellationToken);
        CleanupDeferredCaches();
        RemoveOwnedPackages();
    }

    public Task RemoveLiveAsync(DesktopInstallation? installation, CancellationToken cancellationToken)
    {
        return RemoveRegistrationAsync(installation, cancellationToken);
    }

    public async Task RemoveCommandPluginLiveAsync(DesktopInstallation installation, CancellationToken cancellationToken)
    {
        var installer = new CodexPluginInstaller(paths.UserProfile, null, processRunner, [installation.CliPath], new CodexHookTruster());
        var pluginId = installer.ReadOwnedPluginId();
        var configPath = Path.Combine(paths.CodexHome, "config.toml");
        var config = File.Exists(configPath) ? Toml.ToModel(File.ReadAllText(configPath).TrimStart('\uFEFF')) : new TomlTable();
        var plugins = config.TryGetValue("plugins", out var value) && value is TomlTable entries ? entries : new TomlTable();
        if (pluginId is null)
        {
            if (plugins.Keys.Any(IsCommandPluginId))
            {
                throw new DesktopSetupException("Не удалось проверить прежний плагин лимитов. Обратитесь за помощью перед удалением настроек.");
            }

            return;
        }

        if (!IsCommandPluginId(pluginId))
        {
            throw new DesktopSetupException("Не удалось проверить прежний плагин лимитов. Обратитесь за помощью перед удалением настроек.");
        }

        WriteDeferredCaches(ReadDeferredCaches().Append(pluginId).Distinct(StringComparer.Ordinal).ToArray());
        if (plugins.ContainsKey(pluginId))
        {
            await RunCliAsync(installation.CliPath, ["plugin", "remove", pluginId, "--json"], cancellationToken);
        }
    }

    public void CleanupUnusedPackages()
    {
        try
        {
            CleanupDeferredCaches();
            if (ReadConfiguredSource() is null && ReadConfiguredSource(CustomProviderLimits.LegacyMarketplaceName) is null && Directory.Exists(paths.PackageRoot))
            {
                RemoveOwnedPackages();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or DesktopSetupException)
        {
        }
    }

    private async Task RemoveRegistrationAsync(DesktopInstallation? installation, CancellationToken cancellationToken)
    {
        ValidateExistingSource();
        foreach (var registration in CustomProviderLimits.Registrations)
        {
            await RemoveRegistrationAsync(installation, registration.PluginName, registration.MarketplaceName, cancellationToken);
        }
    }

    private Task RemoveLegacyRegistrationAsync(DesktopInstallation installation, CancellationToken cancellationToken)
    {
        return RemoveRegistrationAsync(installation, CustomProviderLimits.LegacyPluginName, CustomProviderLimits.LegacyMarketplaceName, cancellationToken);
    }

    private async Task RemoveRegistrationAsync(DesktopInstallation? installation, string pluginName, string marketplaceName, CancellationToken cancellationToken)
    {
        ReadConfiguredVersion(marketplaceName);
        var configPath = Path.Combine(paths.CodexHome, "config.toml");
        var config = File.Exists(configPath) ? Toml.ToModel(File.ReadAllText(configPath).TrimStart('\uFEFF')) : new TomlTable();
        var pluginId = pluginName + "@" + marketplaceName;
        var registered = config.TryGetValue("plugins", out var value) && value is TomlTable plugins && plugins.ContainsKey(pluginId);
        var source = ReadConfiguredSource(marketplaceName);
        if ((registered || source is not null) && installation is null)
        {
            throw new DesktopSetupException("Не удалось удалить плагин лимитов. Установите ChatGPT Desktop и повторите удаление настроек.");
        }

        if (registered)
        {
            await RunCliAsync(installation!.CliPath, ["plugin", "remove", pluginId, "--json"], cancellationToken);
        }

        if (source is not null)
        {
            await RunCliAsync(installation!.CliPath, ["plugin", "marketplace", "remove", marketplaceName, "--json"], cancellationToken);
        }
    }

    private void RemoveOwnedPackages()
    {
        LunaPrivateProfile.RejectLinks(paths.PackageRoot);
        if (!Directory.Exists(paths.PackageRoot))
        {
            return;
        }

        foreach (var directory in Directory.EnumerateDirectories(paths.PackageRoot))
        {
            var markerPath = FindOwnershipFile(directory);
            if (!File.Exists(markerPath))
            {
                continue;
            }

            LunaPrivateProfile.RejectLinks(markerPath);
            using var marker = JsonDocument.Parse(File.ReadAllBytes(markerPath));
            if (marker.RootElement.TryGetProperty("application", out var application) && application.GetString() is "CodexCustomProviderSetup" or "LunaDesktopSetup")
            {
                DeleteOwnedPackageDirectory(directory);
            }
        }

        if (!Directory.EnumerateFileSystemEntries(paths.PackageRoot).Any())
        {
            Directory.Delete(paths.PackageRoot);
        }
    }

    private async Task ExtractAsync(string stage, CancellationToken cancellationToken)
    {
        using var stream = openPayload();
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = entry.FullName.Replace('\\', '/');
            if (!relative.StartsWith("marketplace/", StringComparison.Ordinal) || relative.Contains(':') || relative.Split('/').Any(segment => segment is "." or "..") || (entry.ExternalAttributes >> 16 & 0xF000) == 0xA000 || !entries.Add(relative))
            {
                throw InvalidPayload();
            }

            var target = Path.GetFullPath(Path.Combine(stage, relative));
            if (!target.StartsWith(Path.GetFullPath(stage) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw InvalidPayload();
            }

            if (relative.EndsWith('/'))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = entry.Open();
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await input.CopyToAsync(output, cancellationToken);
        }
    }

    private static void PrepareMarketplace(string stage, string destination)
    {
        var marketplace = Path.Combine(stage, "marketplace");
        var plugin = Path.Combine(marketplace, "plugins", "custom-provider-limits");
        string[] required = ["plugin.json", "mcp.json", "connection.json", "bin/OpencodeEtProxy.exe", "ui/index.html", "ui/app.js", "assets/icon.svg"];
        if (required.Any(relative => !File.Exists(Path.Combine(plugin, relative))))
        {
            throw InvalidPayload();
        }

        var catalogPath = Path.Combine(marketplace, ".agents", "plugins", "marketplace.json");
        var catalog = JsonNode.Parse(File.ReadAllText(catalogPath))?.AsObject() ?? throw InvalidPayload();
        var plugins = catalog["plugins"]?.AsArray();
        if ((string?)catalog["name"] != "custom-provider-local" || plugins?.Count != 1 || (string?)plugins[0]?["name"] != "custom-provider-limits" || (string?)plugins[0]?["source"]?["path"] != "./plugins/custom-provider-limits")
        {
            throw InvalidPayload();
        }

        var mcpPath = Path.Combine(plugin, "mcp.json");
        var mcp = JsonNode.Parse(File.ReadAllText(mcpPath))?.AsObject() ?? throw InvalidPayload();
        var server = mcp["mcpServers"]?["custom-provider-limits"]?.AsObject() ?? throw InvalidPayload();
        server["type"] = "stdio";
        var installedRoot = Path.Combine(destination, "marketplace", "plugins", CustomProviderLimits.PluginName);
        server["command"] = "OpencodeEtProxy.exe";
        server["args"] = new JsonArray("mcp-server");
        server["cwd"] = "${PLUGIN_DATA}";
        var environment = server["env"]?.AsObject() ?? new JsonObject();
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        environment["PATH"] = string.Join(';', new[] { Path.Combine(installedRoot, "bin"), system, windows }.Where(path => !string.IsNullOrEmpty(path)));
        environment["CUSTOM_PROVIDER_LIMITS_PACKAGE_ROOT"] = installedRoot;
        server["env"] = environment;
        File.WriteAllText(mcpPath, mcp.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private async Task<string?> RunCliAsync(string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var environment = new Dictionary<string, string> { ["CODEX_HOME"] = paths.CodexHome };
        var result = await processRunner.RunAsync(executable, arguments, paths.WorkingDirectory, environment, TimeSpan.FromSeconds(60), cancellationToken);
        if (result.ExitCode != 0)
        {
            if (arguments.Count >= 3 && arguments[1] == "remove" && (arguments[2] is CustomProviderLimits.PluginId or CustomProviderLimits.LegacyPluginId || IsCommandPluginId(arguments[2])) && result.StandardError.Contains("failed to remove existing plugin cache entry", StringComparison.Ordinal) && (result.StandardError.Contains("os error 5", StringComparison.Ordinal) || result.StandardError.Contains("os error 32", StringComparison.Ordinal)))
            {
                await UnregisterWithDeferredCacheAsync(arguments[2]);
                return null;
            }

            throw new DesktopSetupException(arguments.Contains("remove") ? "Не удалось удалить плагин лимитов. Повторите удаление настроек." : "Не удалось установить плагин лимитов. Повторите установку.", exitCode: result.ExitCode);
        }

        using var output = JsonDocument.Parse(result.StandardOutput);
        return arguments[1] == "add" && output.RootElement.TryGetProperty("version", out var version) ? version.GetString() : null;

        async Task UnregisterWithDeferredCacheAsync(string pluginId)
        {
            var pending = ReadDeferredCaches().Append(pluginId).Distinct(StringComparer.Ordinal).ToArray();
            WriteDeferredCaches(pending);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            using var appServer = await CodexAppServer.StartAsync(executable, paths.UserProfile, paths.CodexHome, timeout.Token);
            var configuration = await appServer.RequestAsync("config/read", 2, new JsonObject { ["includeLayers"] = true }, timeout.Token);
            var configPath = Path.Combine(paths.CodexHome, "config.toml");
            var layers = configuration["layers"]?.AsArray();
            var userLayer = layers?.FirstOrDefault(layer => (string?)layer?["name"]?["type"] == "user" && (string?)layer?["name"]?["file"] is { Length: > 0 } file && string.Equals(ComparisonPath(file), ComparisonPath(configPath), StringComparison.OrdinalIgnoreCase));
            var version = (string?)userLayer?["version"];
            if (string.IsNullOrWhiteSpace(version))
            {
                throw new DesktopSetupException("Не удалось завершить удаление плагина. Повторите действие.");
            }

            var result = await appServer.RequestAsync("config/value/write", 3, new JsonObject
            {
                ["keyPath"] = "plugins." + JsonSerializer.Serialize(pluginId),
                ["value"] = null,
                ["mergeStrategy"] = "replace",
                ["filePath"] = configPath,
                ["expectedVersion"] = version
            }, timeout.Token);
            if ((string?)result["status"] != "ok")
            {
                throw new DesktopSetupException("Не удалось завершить удаление плагина. Повторите действие.");
            }
        }
    }

    private string[] ReadDeferredCaches()
    {
        LunaPrivateProfile.RejectLinks(cacheCleanupPath);
        if (!File.Exists(cacheCleanupPath))
        {
            return [];
        }

        var pending = JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(cacheCleanupPath));
        if (pending is null || pending.Any(id => id is not (CustomProviderLimits.PluginId or CustomProviderLimits.LegacyPluginId) && !IsCommandPluginId(id)))
        {
            throw new DesktopSetupException("Не удалось восстановить очистку плагина. Обратитесь за помощью перед повторным действием.");
        }

        return pending;
    }

    private void WriteDeferredCaches(string[] pending)
    {
        var directory = Path.GetDirectoryName(cacheCleanupPath)!;
        LunaPrivateProfile.RejectLinks(directory);
        new SecureStorage().EnsureProtectedDirectory(directory);
        new AtomicFileWriter().Write(cacheCleanupPath, JsonSerializer.SerializeToUtf8Bytes(pending), true);
    }

    private static bool IsCommandPluginId(string? pluginId)
    {
        return pluginId is not null && Regex.IsMatch(pluginId, "^codex-lb-limits@[A-Za-z0-9_-]+\\z", RegexOptions.CultureInvariant);
    }

    private void CleanupDeferredCaches()
    {
        var pending = ReadDeferredCaches();
        if (pending.Length == 0)
        {
            return;
        }

        var configPath = Path.Combine(paths.CodexHome, "config.toml");
        var config = File.Exists(configPath) ? Toml.ToModel(File.ReadAllText(configPath).TrimStart('\uFEFF')) : new TomlTable();
        var plugins = config.TryGetValue("plugins", out var value) && value is TomlTable entries ? entries : new TomlTable();
        var retained = new List<string>();
        foreach (var pluginId in pending)
        {
            if (plugins.ContainsKey(pluginId))
            {
                retained.Add(pluginId);
                continue;
            }

            var commandInstaller = IsCommandPluginId(pluginId) ? new CodexPluginInstaller(paths.UserProfile, null, processRunner, [], new CodexHookTruster()) : null;
            if (commandInstaller?.ReadOwnedPluginId() is { } sourceId && sourceId != pluginId)
            {
                throw new DesktopSetupException("Не удалось проверить прежний плагин лимитов. Обратитесь за помощью перед удалением настроек.");
            }

            var identity = commandInstaller is not null ? (PluginName: CodexPluginInstaller.PluginName, MarketplaceName: pluginId[(CodexPluginInstaller.PluginName.Length + 1)..]) : CustomProviderLimits.Registrations.Single(registration => registration.PluginName + "@" + registration.MarketplaceName == pluginId);
            var cacheRoot = Path.GetFullPath(Path.Combine(paths.CodexHome, "plugins", "cache"));
            var target = Path.GetFullPath(Path.Combine(cacheRoot, identity.MarketplaceName, identity.PluginName));
            if (!target.StartsWith(cacheRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new DesktopSetupException("Не удалось проверить каталог плагина для очистки.");
            }

            LunaPrivateProfile.RejectLinks(target);
            if (Directory.Exists(target))
            {
                Directory.Delete(target, true);
            }

            commandInstaller?.CleanupUnregistered(paths.CodexHome);
        }

        if (retained.Count == 0)
        {
            File.Delete(cacheCleanupPath);
        }
        else
        {
            WriteDeferredCaches(retained.ToArray());
        }
    }

    private string? ReadConfiguredSource()
    {
        return ReadConfiguredSource(CustomProviderLimits.MarketplaceName);
    }

    private string? ReadConfiguredSource(string marketplaceName)
    {
        var configPath = Path.Combine(paths.CodexHome, "config.toml");
        if (!File.Exists(configPath))
        {
            return null;
        }

        var config = Toml.ToModel(File.ReadAllText(configPath).TrimStart('\uFEFF'));
        if (!config.TryGetValue("marketplaces", out var value) || value is not TomlTable marketplaces || !marketplaces.TryGetValue(marketplaceName, out value))
        {
            return null;
        }

        if (value is not TomlTable source || (string?)source["source_type"] != "local" || !source.TryGetValue("source", out value) || value is not string path)
        {
            throw ForeignSource();
        }

        return ComparisonPath(path);
    }

    private bool HasInstalledVersion(string version)
    {
        var configPath = Path.Combine(paths.CodexHome, "config.toml");
        var config = File.Exists(configPath) ? Toml.ToModel(File.ReadAllText(configPath).TrimStart('\uFEFF')) : new TomlTable();
        if (!config.TryGetValue("plugins", out var value) || value is not TomlTable plugins || !plugins.TryGetValue(PluginId, out value) || value is not TomlTable plugin || plugin.TryGetValue("enabled", out value) && value is false)
        {
            return false;
        }

        var root = Path.Combine(paths.CodexHome, "plugins", "cache", "custom-provider-local", "custom-provider-limits", version);
        var manifest = Path.Combine(root, "plugin.json");
        if (!File.Exists(manifest))
        {
            manifest = Path.Combine(root, ".codex-plugin", "plugin.json");
        }

        if (!File.Exists(manifest))
        {
            return false;
        }

        using var cached = JsonDocument.Parse(File.ReadAllText(manifest));
        return cached.RootElement.GetProperty("name").GetString() == "custom-provider-limits" && cached.RootElement.GetProperty("version").GetString() == version;
    }

    private bool HasCompletePackage(string directory, string version)
    {
        using var stream = openPayload();
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var root = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            var relative = entry.FullName.Replace('\\', '/');
            if (relative.EndsWith('/'))
            {
                continue;
            }

            var target = Path.GetFullPath(Path.Combine(directory, relative));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(target))
            {
                return false;
            }

            LunaPrivateProfile.RejectLinks(target);
        }

        try
        {
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, ManifestPath)));
            return manifest.RootElement.TryGetProperty("name", out var name) && name.GetString() == "custom-provider-limits" && manifest.RootElement.TryGetProperty("version", out var installedVersion) && installedVersion.GetString() == version;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private void DeleteOwnedDirectory(string directory)
    {
        Directory.Delete(ValidateOwnedDirectory(directory), true);
    }

    private void DeleteOwnedPackageDirectory(string directory)
    {
        var target = ValidateOwnedDirectory(directory);
        var markerPath = FindOwnershipFile(target);
        var marker = File.ReadAllBytes(markerPath);
        foreach (var entry in Directory.EnumerateFileSystemEntries(target))
        {
            if (string.Equals(entry, markerPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            LunaPrivateProfile.RejectLinks(entry);
            if (Directory.Exists(entry))
            {
                DeleteOwnedDirectory(entry);
            }
            else
            {
                File.Delete(entry);
            }
        }

        File.Delete(markerPath);
        try
        {
            Directory.Delete(target);
        }
        catch
        {
            if (Directory.Exists(target))
            {
                new AtomicFileWriter().Write(markerPath, marker);
            }

            throw;
        }
    }

    private static string FindOwnershipFile(string directory)
    {
        var current = Path.Combine(directory, OwnershipFile);
        return File.Exists(current) ? current : Path.Combine(directory, LegacyOwnershipFile);
    }

    private string ValidateOwnedDirectory(string directory)
    {
        var root = Path.GetFullPath(paths.PackageRoot) + Path.DirectorySeparatorChar;
        var target = Path.GetFullPath(directory);
        if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || string.Equals(target.TrimEnd(Path.DirectorySeparatorChar), root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            throw new DesktopSetupException("Не удалось проверить каталог временного пакета для очистки.");
        }

        LunaPrivateProfile.RejectLinks(target);
        return target;
    }

    private static DesktopSetupException InvalidPayload()
    {
        return new DesktopSetupException("Встроенный пакет лимитов повреждён или неполон. Загрузите приложение настройки повторно.");
    }

    private static DesktopSetupException ForeignSource()
    {
        return new DesktopSetupException("Источник плагина лимитов содержит другие плагины или неизвестные настройки. Установка остановлена. Обратитесь за помощью, чтобы сохранить существующие плагины.");
    }

    private static string ComparisonPath(string path)
    {
        var ordinary = path;
        if (path.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase))
        {
            ordinary = "\\\\" + path[8..];
        }
        else if (path.StartsWith("\\\\?\\", StringComparison.Ordinal))
        {
            ordinary = path[4..];
        }

        return Path.GetFullPath(ordinary).TrimEnd(Path.DirectorySeparatorChar);
    }
}
