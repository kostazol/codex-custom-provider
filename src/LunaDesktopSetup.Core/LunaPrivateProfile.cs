using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpencodeEtProxy.CodexLb;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.Storage;
using Tomlyn;
using Tomlyn.Model;

namespace LunaDesktopSetup.Core;

internal sealed class LunaPrivateProfile
{
    private const string Marker = CustomProviderLimits.ProfileMarker;
    private readonly string home;
    private readonly string recoveryPath;
    private readonly AtomicFileWriter atomicFileWriter = new();
    private readonly CodexEnvEditor codexEnvEditor = new();

    public LunaPrivateProfile(string home, string recoveryPath)
    {
        this.home = Path.GetFullPath(home);
        this.recoveryPath = Path.GetFullPath(recoveryPath);
    }

    public bool HasPendingRecovery => File.Exists(recoveryPath);

    public void ValidateLiveRecovery()
    {
        if (!HasPendingRecovery)
        {
            return;
        }

        var state = ReadRecovery();
        if (state.StagingHome is null)
        {
            throw new DesktopSetupException("Предыдущее сохранение ключа не завершено. Закройте ChatGPT Desktop и повторите сохранение ключа.") { RequiresDesktopClosed = true };
        }
    }

    public void RecoverPendingForLiveInstallation()
    {
        ValidateLiveRecovery();
        Recover();
    }

    public PrivateProfileSetupState ReadState()
    {
        Validate();
        var configPath = Path.Combine(home, "config.toml");
        string? baseUrl = null;
        if (File.Exists(configPath))
        {
            var table = Toml.ToModel(File.ReadAllText(configPath));
            var endpoint = (string)((TomlTable)((TomlTable)table["model_providers"])["codex-lb"])["base_url"];
            baseUrl = new CodexLbConnection(endpoint).BaseUri.AbsoluteUri.TrimEnd('/');
        }

        var apiKey = ReadKey();
        var hasKey = !string.IsNullOrWhiteSpace(apiKey) && !apiKey.Any(character => char.IsWhiteSpace(character) || char.IsControl(character));
        return new PrivateProfileSetupState(baseUrl, hasKey, Directory.Exists(home));
    }

    public string? ReadKey()
    {
        Validate();
        var path = Path.Combine(home, ".env");
        return File.Exists(path) ? codexEnvEditor.GetApiKey(File.ReadAllText(path)) : null;
    }

    public void Validate()
    {
        Validate(false);
    }

    private void Validate(bool allowTemporaryFiles)
    {
        RejectLinks(home);
        if (!Directory.Exists(home))
        {
            return;
        }

        foreach (var path in Directory.EnumerateFileSystemEntries(home))
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 || Path.GetFileName(path) is not ("config.toml" or ".env") && (!allowTemporaryFiles || !IsAtomicTemporaryFile(path)))
            {
                throw new DesktopSetupException("Настройки просмотра лимитов содержат неизвестные данные. Обратитесь за помощью перед повторной настройкой.");
            }
        }

        var configPath = Path.Combine(home, "config.toml");
        if (File.Exists(configPath))
        {
            var lines = File.ReadAllLines(configPath);
            if (lines.Length != 3 || lines[0] is not (Marker or CustomProviderLimits.LegacyProfileMarker) || lines[1] != "[model_providers.codex-lb]" || !Regex.IsMatch(lines[2], "^base_url = \"[^\"\\r\\n]+\"$", RegexOptions.CultureInvariant) || Toml.Parse(File.ReadAllText(configPath)).HasErrors)
            {
                throw new DesktopSetupException("Настройки просмотра лимитов изменены вручную. Обратитесь за помощью перед повторной настройкой.");
            }
        }

        var envPath = Path.Combine(home, ".env");
        if (File.Exists(envPath))
        {
            var lines = File.ReadAllLines(envPath);
            if (lines.Length != 2 || lines[0] is not (Marker or CustomProviderLimits.LegacyProfileMarker) || !lines[1].StartsWith("CODEXLB_API_KEY=\"", StringComparison.Ordinal))
            {
                throw new DesktopSetupException("Сохранённый ключ для просмотра лимитов изменён вручную. Обратитесь за помощью перед повторной настройкой.");
            }

            codexEnvEditor.GetApiKey(File.ReadAllText(envPath));
        }
    }

    public void Save(string baseUrl, string apiKey)
    {
        Validate();
        Recover();
        var configPath = Path.Combine(home, "config.toml");
        var envPath = Path.Combine(home, ".env");
        var originalConfig = File.Exists(configPath) ? File.ReadAllBytes(configPath) : null;
        var originalEnv = File.Exists(envPath) ? File.ReadAllBytes(envPath) : null;
        var originalKey = ReadKey();
        var config = Encoding.UTF8.GetBytes(Marker + "\r\n[model_providers.codex-lb]\r\nbase_url = " + JsonSerializer.Serialize(baseUrl) + "\r\n");
        var env = Encoding.UTF8.GetBytes(codexEnvEditor.Apply(Marker + "\r\n", apiKey));
        var existed = Directory.Exists(home);
        var recoveryDirectory = Path.GetDirectoryName(recoveryPath)!;
        RejectLinks(recoveryDirectory);
        new SecureStorage().EnsureProtectedDirectory(recoveryDirectory);
        atomicFileWriter.Write(recoveryPath, JsonSerializer.SerializeToUtf8Bytes(new PrivateProfileRecovery(home, originalConfig, originalEnv)), true);
        Directory.CreateDirectory(home);
        if (OperatingSystem.IsWindows())
        {
            ProtectDirectory(home);
        }
        else
        {
            new SecureStorage().EnsureProtectedDirectory(home);
        }

        try
        {
            atomicFileWriter.Write(configPath, config, true);
            if (!string.Equals(originalKey, apiKey, StringComparison.Ordinal))
            {
                atomicFileWriter.Write(envPath, env, true);
            }
        }
        catch
        {
            Recover();
            if (!existed && !Directory.EnumerateFileSystemEntries(home).Any())
            {
                Directory.Delete(home);
            }

            throw;
        }

        File.Delete(recoveryPath);
    }

    public void CreateForLiveInstallation(string baseUrl, string apiKey)
    {
        RecoverPendingForLiveInstallation();
        Validate();
        if (Directory.Exists(home))
        {
            if (Directory.EnumerateFileSystemEntries(home).Any())
            {
                throw new DesktopSetupException("Настройки просмотра лимитов уже существуют. Для изменения ключа используйте «Сохранить ключ».");
            }

            Directory.Delete(home);
        }

        var staging = home + ".staging-" + Guid.NewGuid().ToString("N");
        var recoveryDirectory = Path.GetDirectoryName(recoveryPath)!;
        RejectLinks(recoveryDirectory);
        new SecureStorage().EnsureProtectedDirectory(recoveryDirectory);
        atomicFileWriter.Write(recoveryPath, JsonSerializer.SerializeToUtf8Bytes(new PrivateProfileRecovery(home, null, null) { StagingHome = staging }), true);
        Directory.CreateDirectory(staging);
        if (OperatingSystem.IsWindows())
        {
            ProtectDirectory(staging);
        }
        else
        {
            new SecureStorage().EnsureProtectedDirectory(staging);
        }

        var config = Encoding.UTF8.GetBytes(Marker + "\r\n[model_providers.codex-lb]\r\nbase_url = " + JsonSerializer.Serialize(baseUrl) + "\r\n");
        var env = Encoding.UTF8.GetBytes(codexEnvEditor.Apply(Marker + "\r\n", apiKey));
        atomicFileWriter.Write(Path.Combine(staging, "config.toml"), config, true);
        atomicFileWriter.Write(Path.Combine(staging, ".env"), env, true);
        Directory.Move(staging, home);
        File.Delete(recoveryPath);
    }

    public void RecoverPending()
    {
        Recover();
    }

    public void Remove()
    {
        Validate();
        foreach (var name in new[] { "config.toml", ".env" })
        {
            var path = Path.Combine(home, name);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        if (Directory.Exists(home) && !Directory.EnumerateFileSystemEntries(home).Any())
        {
            Directory.Delete(home);
        }

        File.Delete(recoveryPath);
    }

    public static void RejectLinks(string path)
    {
        for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new DesktopSetupException("Не удалось проверить папку настроек. Обратитесь за помощью перед повторной настройкой.");
            }
        }
    }

    private void Restore(string path, byte[]? bytes)
    {
        if (bytes is null)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        else
        {
            atomicFileWriter.Write(path, bytes, true);
        }
    }

    private void Recover()
    {
        if (!File.Exists(recoveryPath))
        {
            return;
        }

        var state = ReadRecovery();
        if (state.StagingHome is not null)
        {
            RecoverPublication(state.StagingHome);
            return;
        }

        var restored = true;
        try
        {
            Restore(Path.Combine(home, "config.toml"), state.OriginalConfig);
        }
        catch
        {
            restored = false;
        }

        try
        {
            Restore(Path.Combine(home, ".env"), state.OriginalEnv);
        }
        catch
        {
            restored = false;
        }

        if (!restored)
        {
            throw new DesktopSetupException("Сохранение настроек лимитов не завершено. Данные для восстановления сохранены. Обратитесь за помощью.");
        }

        File.Delete(recoveryPath);
    }

    private PrivateProfileRecovery ReadRecovery()
    {
        RejectLinks(recoveryPath);
        var state = JsonSerializer.Deserialize<PrivateProfileRecovery>(File.ReadAllBytes(recoveryPath));
        if (state is null || !string.Equals(state.ProfileHome, home, StringComparison.OrdinalIgnoreCase) || state.StagingHome is not null && (state.OriginalConfig is not null || state.OriginalEnv is not null || !state.StagingHome.StartsWith(home + ".staging-", StringComparison.OrdinalIgnoreCase) || !Guid.TryParseExact(state.StagingHome[(home.Length + ".staging-".Length)..], "N", out _)))
        {
            throw new DesktopSetupException("Не удалось восстановить сохранённые настройки лимитов. Обратитесь за помощью перед повторной настройкой.");
        }

        return state;
    }

    private void RecoverPublication(string staging)
    {
        RejectLinks(staging);
        var staged = new LunaPrivateProfile(staging, recoveryPath);
        staged.Validate(true);
        if (Directory.Exists(staging))
        {
            foreach (var temporary in Directory.EnumerateFiles(staging).Where(IsAtomicTemporaryFile))
            {
                File.Delete(temporary);
            }
        }

        if (!Directory.Exists(home) && Directory.Exists(staging))
        {
            var state = staged.ReadState();
            if (state.HasSavedKey && state.BaseUrl is not null)
            {
                Directory.Move(staging, home);
            }
        }

        if (Directory.Exists(staging))
        {
            foreach (var name in new[] { "config.toml", ".env" })
            {
                var path = Path.Combine(staging, name);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            Directory.Delete(staging);
        }

        Validate();
        File.Delete(recoveryPath);
    }

    private static bool IsAtomicTemporaryFile(string path)
    {
        return Regex.IsMatch(Path.GetFileName(path), "\\A\\.(?:config\\.toml|\\.env)\\.[0-9a-f]{32}\\.tmp\\z", RegexOptions.CultureInvariant);
    }

    [SupportedOSPlatform("windows")]
    private static void ProtectDirectory(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new DesktopSetupException("Не удалось определить пользователя Windows для защиты ключа.");
        var permissions = new DirectorySecurity();
        permissions.SetAccessRuleProtection(true, false);
        permissions.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        permissions.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).SetAccessControl(permissions);
    }
}
