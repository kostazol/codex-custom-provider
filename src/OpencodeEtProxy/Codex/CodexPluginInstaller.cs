using System.Reflection;
using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using OpencodeEtProxy.Processes;
using OpencodeEtProxy.Storage;
using Tomlyn;
using Tomlyn.Model;

namespace OpencodeEtProxy.Codex;

public interface ICodexPluginInstaller
{
    Task InstallAsync(string? codexHome, Uri endpoint, CancellationToken cancellationToken);
    Task UninstallAsync(string? codexHome, CancellationToken cancellationToken);
}

public sealed class CodexPluginInstaller : ICodexPluginInstaller
{
    public const string PluginName = "codex-lb-limits";
    private const string Marker = ".opencode-et-proxy-plugin.json";
    private static readonly string[] ManagedFiles = [".codex-plugin/plugin.json", "skills/codex-lb-limits/SKILL.md", "scripts/limits.ps1", "hooks/hooks.json", "hooks/usage-hook.ps1", "bin/OpencodeEtProxy.exe"];
    private readonly string profile;
    private readonly string executable;
    private readonly IProcessRunner runner;
    private readonly IReadOnlyList<string>? cliCandidates;
    private readonly ICodexHookTruster hookTruster;
    private readonly AtomicFileWriter writer = new();

    public CodexPluginInstaller(string? profile = null, string? executable = null, IProcessRunner? runner = null, IReadOnlyList<string>? cliCandidates = null, ICodexHookTruster? hookTruster = null)
    {
        this.profile = Path.GetFullPath(profile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        this.executable = Path.GetFullPath(executable ?? Environment.ProcessPath ?? throw new InvalidOperationException("Не найден исполняемый файл утилиты."));
        this.runner = runner ?? new SystemProcessRunner();
        this.cliCandidates = cliCandidates;
        this.hookTruster = hookTruster ?? new CodexHookTruster();
    }

    public string PluginDirectory => Path.Combine(profile, "plugins", PluginName);
    public string MarketplacePath => Path.Combine(profile, ".agents", "plugins", "marketplace.json");

    public async Task InstallAsync(string? codexHome, Uri endpoint, CancellationToken cancellationToken)
    {
        if (!File.Exists(executable) || (OperatingSystem.IsWindows() && !executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Для установки плагина нужен собранный OpencodeEtProxy.exe.");
        }

        // An embedded assembly has no Location in a single-file publish; here that is the package check.
#pragma warning disable IL3000
        var isSingleFile = string.IsNullOrEmpty(Assembly.GetExecutingAssembly().Location);
#pragma warning restore IL3000
        if (Path.GetFullPath(executable).Equals(Path.GetFullPath(Environment.ProcessPath ?? ""), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
            (!Path.GetFileName(executable).Equals("OpencodeEtProxy.exe", StringComparison.OrdinalIgnoreCase) || !isSingleFile))
        {
            throw new InvalidOperationException("Для установки автономного плагина запустите self-contained OpencodeEtProxy.exe из архива win-x64.");
        }

        var directory = PluginDirectory;
        ValidatePaths();
        ValidateOwnership();
        var marketplace = LoadMarketplace();
        var entries = (JsonArray)marketplace["plugins"]!;
        var matches = entries.OfType<JsonObject>().Where(node => (string?)node["name"] == PluginName).ToArray();
        if (matches.Length > 1) throw new InvalidDataException("Marketplace содержит повторяющееся имя плагина.");
        var existing = matches.SingleOrDefault();
        if (existing is not null && !OwnedEntry(existing))
        {
            throw new InvalidOperationException("Имя плагина уже занято другой записью в личном marketplace.");
        }

        var configPath = Path.Combine(CodexConfigurator.ResolveHome(codexHome), "config.toml");
        var snapshots = ManagedFiles.Append(Marker).Select(file => Path.Combine(directory, file)).Append(MarketplacePath).Append(configPath)
            .ToDictionary(path => path, path => File.Exists(path) ? File.ReadAllBytes(path) : null);
        string? registeredCli = null;
        try
        {
            Directory.CreateDirectory(Path.Combine(directory, ".codex-plugin"));
            Directory.CreateDirectory(Path.Combine(directory, "skills", PluginName));
            Directory.CreateDirectory(Path.Combine(directory, "scripts"));
            Directory.CreateDirectory(Path.Combine(directory, "hooks"));
            Directory.CreateDirectory(Path.Combine(directory, "bin"));
            var manifest = JsonNode.Parse(ReadResource("OpencodeEtProxy.CodexPlugin.plugin.json")) as JsonObject ?? throw new InvalidDataException("Некорректный манифест плагина.");
            manifest["version"] = "1.0.0+codex.local-" + Guid.NewGuid().ToString("N")[..12];
            WriteText(Path.Combine(directory, ".codex-plugin", "plugin.json"), manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            CopyResource("OpencodeEtProxy.CodexPlugin.SKILL.md", Path.Combine(directory, "skills", PluginName, "SKILL.md"));
            var script = ReadResource("OpencodeEtProxy.CodexPlugin.limits.ps1");
            var arguments = new List<string>
            {
                "--codex-home",
                PsLiteral(CodexConfigurator.ResolveHome(codexHome))
            };
            arguments.Add("--url");
            arguments.Add(PsLiteral(endpoint.ToString()));
            script = script.Replace("& $binary usage --no-prompt --client codex", "& $binary usage --no-prompt --client codex " + string.Join(' ', arguments), StringComparison.Ordinal);
            WriteText(Path.Combine(directory, "scripts", "limits.ps1"), script, bom: true);
            var windowsHookCommand = "& (Join-Path $env:PLUGIN_ROOT 'hooks/usage-hook.ps1')";
            var hookConfig = ReadResource("OpencodeEtProxy.CodexPlugin.hooks.json")
                .Replace("__ENCODED_WINDOWS_COMMAND__", Convert.ToBase64String(Encoding.Unicode.GetBytes(windowsHookCommand)), StringComparison.Ordinal);
            WriteText(Path.Combine(directory, "hooks", "hooks.json"), hookConfig);
            var hookScript = ReadResource("OpencodeEtProxy.CodexPlugin.usage-hook.ps1")
                .Replace("__CODEX_HOME__", PsLiteral(CodexConfigurator.ResolveHome(codexHome)), StringComparison.Ordinal)
                .Replace("__ENDPOINT__", PsLiteral(endpoint.ToString()), StringComparison.Ordinal)
                .Replace("__PLUGIN_ID__", Regex.Escape($"{PluginName}@{(string)marketplace["name"]!}"), StringComparison.Ordinal);
            WriteText(Path.Combine(directory, "hooks", "usage-hook.ps1"), hookScript, bom: true);
            var bundledExecutable = Path.Combine(directory, "bin", "OpencodeEtProxy.exe");
            if (!Path.GetFullPath(executable).Equals(Path.GetFullPath(bundledExecutable), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                writer.Write(bundledExecutable, File.ReadAllBytes(executable));
            }
            WriteText(Path.Combine(directory, Marker), JsonSerializer.Serialize(new { owner = "OpencodeEtProxy", version = 2, hashes = ManagedFiles.ToDictionary(file => file, file => Hash(File.ReadAllBytes(Path.Combine(directory, file)))) }));

            var entryIndex = existing is null ? entries.Count : entries.IndexOf(existing);
            if (existing is not null) entries.RemoveAt(entryIndex);
            entries.Insert(entryIndex, new JsonObject
            {
                ["name"] = PluginName,
                ["source"] = new JsonObject { ["source"] = "local", ["path"] = $"./plugins/{PluginName}" },
                ["policy"] = new JsonObject { ["installation"] = "AVAILABLE", ["authentication"] = "ON_USE" },
                ["category"] = "Productivity"
            });
            Directory.CreateDirectory(Path.GetDirectoryName(MarketplacePath)!);
            WriteText(MarketplacePath, marketplace.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            registeredCli = await RunCodexAsync("add", (string)marketplace["name"]!, codexHome, cancellationToken);
            await hookTruster.TrustPendingAsync(registeredCli, profile, CodexConfigurator.ResolveHome(codexHome), $"{PluginName}@{(string)marketplace["name"]!}", cancellationToken);
        }
        catch (Exception installError)
        {
            Exception? rollbackError = null;
            try
            {
                if (registeredCli is not null && existing is null)
                    await RunCodexAsync("remove", (string)marketplace["name"]!, codexHome, CancellationToken.None);
            }
            catch (Exception error) { rollbackError = error; }
            finally
            {
                foreach (var snapshot in snapshots.Where(item => item.Key != configPath))
                {
                    if (snapshot.Value is null)
                    {
                        File.Delete(snapshot.Key);
                    }
                    else if (!File.Exists(snapshot.Key) || !File.ReadAllBytes(snapshot.Key).AsSpan().SequenceEqual(snapshot.Value))
                    {
                        writer.Write(snapshot.Key, snapshot.Value);
                    }
                }

                RemoveEmptyDirectories(directory);
            }
            try
            {
                if (registeredCli is not null && existing is not null)
                    await RunCodexAsync("add", (string)marketplace["name"]!, codexHome, CancellationToken.None);
            }
            catch (Exception error) { rollbackError = error; }
            finally
            {
                if (snapshots[configPath] is { } configBytes)
                {
                    if (!File.Exists(configPath) || !File.ReadAllBytes(configPath).AsSpan().SequenceEqual(configBytes))
                    {
                        writer.Write(configPath, configBytes);
                    }
                }
                else
                {
                    File.Delete(configPath);
                }
            }
            if (rollbackError is not null) throw new AggregateException("Установка плагина и восстановление регистрации не завершены.", installError, rollbackError);
            throw;
        }
    }

    public async Task UninstallAsync(string? codexHome, CancellationToken cancellationToken)
    {
        var directory = PluginDirectory;
        ValidatePaths();
        if (!File.Exists(Path.Combine(directory, Marker)))
        {
            return;
        }

        ValidateOwnership();
        var marketplace = LoadMarketplace();
        var entries = (JsonArray)marketplace["plugins"]!;
        var matches = entries.OfType<JsonObject>().Where(node => (string?)node["name"] == PluginName).ToArray();
        if (matches.Length > 1) throw new InvalidDataException("Marketplace содержит повторяющееся имя плагина.");
        var existing = matches.SingleOrDefault();
        if (existing is null || !OwnedEntry(existing))
        {
            throw new InvalidOperationException("Запись плагина изменилась; автоматическое удаление остановлено.");
        }

        var marketplaceName = (string)marketplace["name"]!;
        var configPath = Path.Combine(CodexConfigurator.ResolveHome(codexHome), "config.toml");
        var snapshots = ManagedFiles.Append(Marker).Select(file => Path.Combine(directory, file)).Append(MarketplacePath).Append(configPath)
            .ToDictionary(path => path, path => File.Exists(path) ? File.ReadAllBytes(path) : null);
        var registrationRemoved = false;
        try
        {
            await RunCodexAsync("remove", marketplaceName, codexHome, cancellationToken);
            registrationRemoved = true;
            RemoveOwnTrustState(CodexConfigurator.ResolveHome(codexHome), marketplaceName);
            entries.Remove(existing);
            WriteText(MarketplacePath, marketplace.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            foreach (var file in ManagedFiles.Append(Marker))
            {
                File.Delete(Path.Combine(directory, file));
            }

            RemoveEmptyDirectories(directory);
        }
        catch (Exception uninstallError)
        {
            var failures = new List<Exception> { uninstallError };
            foreach (var snapshot in snapshots.Where(item => item.Key != configPath))
            {
                try
                {
                    if (snapshot.Value is null)
                    {
                        File.Delete(snapshot.Key);
                    }
                    else if (!File.Exists(snapshot.Key) || !File.ReadAllBytes(snapshot.Key).AsSpan().SequenceEqual(snapshot.Value))
                    {
                        writer.Write(snapshot.Key, snapshot.Value);
                    }
                }
                catch (Exception error)
                {
                    failures.Add(error);
                }
            }

            try
            {
                if (registrationRemoved)
                {
                    await RunCodexAsync("add", marketplaceName, codexHome, CancellationToken.None);
                }
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
            finally
            {
                try
                {
                    if (snapshots[configPath] is { } configBytes)
                    {
                        if (!File.Exists(configPath) || !File.ReadAllBytes(configPath).AsSpan().SequenceEqual(configBytes))
                        {
                            writer.Write(configPath, configBytes);
                        }
                    }
                    else
                    {
                        File.Delete(configPath);
                    }
                }
                catch (Exception error)
                {
                    failures.Add(error);
                }
            }

            if (failures.Count > 1)
            {
                throw new AggregateException("Удаление плагина и восстановление регистрации не завершены.", failures);
            }

            throw;
        }
    }

    public string? ReadOwnedPluginId()
    {
        var marketplace = ReadRemovalMarketplace();
        return marketplace is null ? null : PluginName + "@" + (string)marketplace["name"]!;
    }

    public async Task RemoveForResetAsync(string? codexHome, CancellationToken cancellationToken)
    {
        var pluginId = ReadOwnedPluginId();
        if (pluginId is null)
        {
            return;
        }

        var home = CodexConfigurator.ResolveHome(codexHome);
        var configPath = Path.Combine(home, "config.toml");
        var config = File.Exists(configPath) ? Toml.ToModel(File.ReadAllText(configPath).TrimStart('\uFEFF')) : new TomlTable();
        if (config.TryGetValue("plugins", out var value) && value is TomlTable plugins && plugins.ContainsKey(pluginId))
        {
            await RunCodexAsync("remove", pluginId[(PluginName.Length + 1)..], codexHome, cancellationToken);
        }

        CleanupUnregistered(home);
    }

    public void CleanupUnregistered(string? codexHome)
    {
        var marketplace = ReadRemovalMarketplace();
        if (marketplace is null)
        {
            return;
        }

        var marketplaceName = (string)marketplace["name"]!;
        var pluginId = PluginName + "@" + marketplaceName;
        var home = CodexConfigurator.ResolveHome(codexHome);
        var configPath = Path.Combine(home, "config.toml");
        var config = File.Exists(configPath) ? Toml.ToModel(File.ReadAllText(configPath).TrimStart('\uFEFF')) : new TomlTable();
        if (config.TryGetValue("plugins", out var value) && value is TomlTable plugins && plugins.ContainsKey(pluginId))
        {
            throw new InvalidOperationException("Не удалось завершить удаление плагина лимитов. Повторите удаление.");
        }

        var entries = (JsonArray)marketplace["plugins"]!;
        RemoveOwnTrustState(home, marketplaceName);
        if (entries.OfType<JsonObject>().SingleOrDefault(node => (string?)node["name"] == PluginName) is { } existing)
        {
            entries.Remove(existing);
            WriteText(MarketplacePath, marketplace.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }

        foreach (var file in ManagedFiles.Append(Marker))
        {
            var path = Path.Combine(PluginDirectory, file);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        RemoveEmptyDirectories(PluginDirectory);
    }

    private JsonObject? ReadRemovalMarketplace()
    {
        ValidatePaths();
        if (!File.Exists(Path.Combine(PluginDirectory, Marker)))
        {
            return null;
        }

        ValidateOwnership();
        var marketplace = LoadMarketplace();
        var entries = (JsonArray)marketplace["plugins"]!;
        var matches = entries.OfType<JsonObject>().Where(node => (string?)node["name"] == PluginName).ToArray();
        if (matches.Length > 1 || matches.SingleOrDefault() is { } entry && !OwnedEntry(entry))
        {
            throw new InvalidDataException("Запись прежнего плагина лимитов содержит неизвестные данные.");
        }

        return marketplace;
    }

    private JsonObject LoadMarketplace()
    {
        if (!File.Exists(MarketplacePath))
        {
            return new JsonObject
            {
                ["name"] = "personal",
                ["interface"] = new JsonObject { ["displayName"] = "Personal" },
                ["plugins"] = new JsonArray()
            };
        }

        var root = JsonNode.Parse(File.ReadAllText(MarketplacePath)) as JsonObject;
        if (root?["name"] is not JsonValue name || !name.TryGetValue<string>(out var marketplaceName) ||
            string.IsNullOrWhiteSpace(marketplaceName) || !Regex.IsMatch(marketplaceName, "^[A-Za-z0-9_-]+$", RegexOptions.CultureInvariant) || root["plugins"] is not JsonArray)
        {
            throw new InvalidDataException("Личный marketplace.json имеет неожиданный формат.");
        }

        return root;
    }

    private static bool OwnedEntry(JsonObject entry) =>
        entry["source"] is JsonObject source && (string?)source["source"] == "local" && (string?)source["path"] == $"./plugins/{PluginName}";

    private async Task<string> RunCodexAsync(string command, string marketplaceName, string? codexHome, CancellationToken cancellationToken)
    {
        var environment = new Dictionary<string, string> { ["CODEX_HOME"] = CodexConfigurator.ResolveHome(codexHome), ["HOME"] = profile, ["USERPROFILE"] = profile };
        var attempts = new List<string>();
        foreach (var executableName in cliCandidates ?? CodexCliCandidates())
        {
            try
            {
                var result = await runner.RunAsync(executableName, ["plugin", command, $"{PluginName}@{marketplaceName}"], profile, environment, TimeSpan.FromMinutes(2), cancellationToken);
                if (result.ExitCode == 0)
                {
                    return executableName;
                }

                attempts.Add($"{CliKind(executableName)}: exit {result.ExitCode}, {FailureKind(result.StandardError + " " + result.StandardOutput)}");
            }
            catch (Exception error) when (error is Win32Exception or FileNotFoundException or DirectoryNotFoundException)
            {
                attempts.Add($"{CliKind(executableName)}: launch failed ({error.GetType().Name})");
            }
        }

        throw new CodexPluginCommandException(command, attempts);
    }

    private static IEnumerable<string> CodexCliCandidates()
    {
        if (OperatingSystem.IsWindows())
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenAI", "Codex", "bin");
            if (Directory.Exists(directory))
            {
                string[] candidates;
                try
                {
                    candidates = Directory.GetDirectories(directory)
                        .Select(path => Path.Combine(path, "codex.exe"))
                        .Where(File.Exists)
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .ToArray();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    candidates = [];
                }

                foreach (var candidate in candidates)
                {
                    yield return candidate;
                }
            }

            yield return "codex.cmd";
        }
        else
        {
            yield return "codex";
        }
    }

    private static string CliKind(string executable) => Path.IsPathFullyQualified(executable) ? "Codex Desktop CLI" : "Codex CLI in PATH";

    private static string FailureKind(string output)
    {
        if (output.Contains("access is denied", StringComparison.OrdinalIgnoreCase) || output.Contains("permission denied", StringComparison.OrdinalIgnoreCase) || output.Contains("EPERM", StringComparison.OrdinalIgnoreCase)) return "PermissionDenied";
        if (output.Contains("unknown command", StringComparison.OrdinalIgnoreCase) || output.Contains("unrecognized subcommand", StringComparison.OrdinalIgnoreCase)) return "UnsupportedPluginCommand";
        if (output.Contains("marketplace", StringComparison.OrdinalIgnoreCase) && output.Contains("not found", StringComparison.OrdinalIgnoreCase)) return "MarketplaceNotFound";
        if (output.Contains("invalid", StringComparison.OrdinalIgnoreCase) && output.Contains("manifest", StringComparison.OrdinalIgnoreCase)) return "InvalidPluginManifest";
        if (output.Contains("already installed", StringComparison.OrdinalIgnoreCase)) return "AlreadyInstalled";
        return "CliFailed";
    }

    private void RemoveOwnTrustState(string codexHome, string marketplaceName)
    {
        var configPath = Path.Combine(codexHome, "config.toml");
        if (!File.Exists(configPath)) return;

        var content = File.ReadAllText(configPath);
        var prefix = Regex.Escape($"{PluginName}@{marketplaceName}:");
        // Remove only Codex's generated trust table for our plugin. Leave all other hook state intact.
        var pattern = $@"^\[hooks\.state\.""{prefix}[^""\r\n]+""\]\r?\ntrusted_hash\s*=\s*""[^""\r\n]+""\r?\n(?:\r?\n)?";
        var updated = Regex.Replace(content, pattern, "", RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (updated == content) return;

        var bytes = File.ReadAllBytes(configPath);
        var bom = bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF });
        WriteText(configPath, updated, bom);
    }

    private static string PsLiteral(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    private void CopyResource(string name, string destination) => WriteText(destination, ReadResource(name));

    private void WriteText(string path, string text, bool bom = false)
    {
        var encoding = new UTF8Encoding(bom);
        writer.Write(path, encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray());
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private void ValidatePaths()
    {
        foreach (var target in ManagedFiles.Append(Marker).Select(file => Path.Combine(PluginDirectory, file)).Append(MarketplacePath))
        {
            for (var path = target; path is not null && path.Length > profile.Length; path = Path.GetDirectoryName(path))
            {
                if (File.Exists(path) || Directory.Exists(path))
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("Путь плагина или marketplace является ссылкой; изменения остановлены.");
            }
            if (Directory.Exists(target)) throw new InvalidDataException("Путь файла плагина занят каталогом.");
        }
    }

    private void ValidateOwnership()
    {
        if (!Directory.Exists(PluginDirectory)) return;
        var markerPath = Path.Combine(PluginDirectory, Marker);
        if (!File.Exists(markerPath)) throw new InvalidDataException("Папка плагина не принадлежит утилите.");
        var marker = JsonNode.Parse(File.ReadAllText(markerPath));
        if ((string?)marker?["owner"] != "OpencodeEtProxy" || (int?)marker?["version"] is not (1 or 2))
            throw new InvalidDataException("Некорректный маркер владельца плагина.");
        if ((int?)marker["version"] == 2)
        {
            var hashes = marker["hashes"] as JsonObject ?? throw new InvalidDataException("Нет хешей файлов плагина.");
            foreach (var file in ManagedFiles)
            {
                var expectedHash = (string?)hashes[file];
                var path = Path.Combine(PluginDirectory, file);
                if (expectedHash is null || File.Exists(path) && Hash(File.ReadAllBytes(path)) != expectedHash)
                    throw new InvalidDataException("Файлы плагина изменены пользователем; автоматическая перезапись или удаление остановлены.");
            }
        }
    }

    private static void RemoveEmptyDirectories(string directory)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var child in Directory.GetDirectories(directory))
        {
            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) RemoveEmptyDirectories(child);
        }
        if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
    }

    private static string ReadResource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new InvalidDataException($"Ресурс {name} отсутствует.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
