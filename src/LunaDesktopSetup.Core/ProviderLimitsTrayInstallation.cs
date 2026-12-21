using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpencodeEtProxy.Storage;

namespace LunaDesktopSetup.Core;

public sealed class ProviderLimitsTrayInstallation
{
    // Increment when the --limits-tray runtime needs to be replaced, independently of the setup release.
    public const int CurrentTrayVersion = 2;

    private const int LegacyTrayVersion = 1;
    private const string Ownership = "CodexCustomProvider tray installation v1";
    private readonly DesktopSetupPaths paths;
    private readonly IProviderLimitsTrayStartup providerLimitsTrayStartup;
    private readonly int trayVersion;
    private readonly AtomicFileWriter atomicFileWriter = new();

    public ProviderLimitsTrayInstallation(DesktopSetupPaths paths, IProviderLimitsTrayStartup providerLimitsTrayStartup, int trayVersion = CurrentTrayVersion)
    {
        this.paths = paths;
        this.providerLimitsTrayStartup = providerLimitsTrayStartup;
        this.trayVersion = trayVersion;
    }

    public bool HasInstallation => File.Exists(SettingsPath(paths));

    public TraySetupState ReadState()
    {
        var record = ReadRecord(paths);
        var running = ProviderLimitsTraySession.IsRunning(paths);
        if (record is null)
        {
            return new TraySetupState(false, running, false, false);
        }

        var exists = HasTrayExecutable(record);
        var command = ReadOwnedStartup();
        return new TraySetupState(true, running, command is not null, exists && IsTrayVersionCurrent(record));
    }

    public async Task InstallAsync(string sourceExecutable, Version setupVersion, bool autoStart, CancellationToken cancellationToken)
    {
        var record = ReadRecord(paths);
        ReadOwnedStartup();
        cancellationToken.ThrowIfCancellationRequested();

        var replaceTray = record is null || !HasTrayExecutable(record) || !IsTrayVersionCurrent(record);
        var rememberSetup = ShouldRememberSetup(record, setupVersion);
        if (replaceTray || rememberSetup)
        {
            var hash = await RetainExecutableAsync(sourceExecutable, cancellationToken);
            var next = record ?? new ProviderLimitsTrayInstallationRecord(Ownership, hash);
            if (replaceTray)
            {
                await ProviderLimitsTraySession.StopAsync(paths, cancellationToken);
                next = next with { Sha256 = hash, TrayVersion = trayVersion };
            }

            if (rememberSetup)
            {
                next = next with { SetupSha256 = hash, SetupVersion = setupVersion };
            }

            WriteRecord(next);
        }

        SetAutoStart(autoStart);
    }

    public async Task RememberSetupAsync(string sourceExecutable, Version setupVersion, CancellationToken cancellationToken)
    {
        var record = ReadRecord(paths);
        if (record is null || !ShouldRememberSetup(record, setupVersion))
        {
            return;
        }

        var hash = await RetainExecutableAsync(sourceExecutable, cancellationToken);
        WriteRecord(record with { SetupSha256 = hash, SetupVersion = setupVersion });
    }

    private bool IsTrayVersionCurrent(ProviderLimitsTrayInstallationRecord record)
    {
        return (record.TrayVersion ?? LegacyTrayVersion) >= trayVersion;
    }

    private bool HasTrayExecutable(ProviderLimitsTrayInstallationRecord record)
    {
        var executable = ExecutablePath(paths, record.Sha256);
        LunaPrivateProfile.RejectLinks(executable);
        if (!File.Exists(executable))
        {
            return false;
        }

        if (Hash(File.ReadAllBytes(executable)) != record.Sha256)
        {
            throw new DesktopSetupException("Файлы индикатора изменены вручную. Обратитесь за помощью перед обновлением.");
        }

        return true;
    }

    private bool ShouldRememberSetup(ProviderLimitsTrayInstallationRecord? record, Version setupVersion)
    {
        return record?.SetupVersion is null || setupVersion > record.SetupVersion ||
            setupVersion == record.SetupVersion && !HasVerifiedExecutable(paths, record.SetupSha256!);
    }

    private async Task<string> RetainExecutableAsync(string sourceExecutable, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(sourceExecutable, cancellationToken);
        var hash = Hash(bytes);
        var executable = ExecutablePath(paths, hash);
        LunaPrivateProfile.RejectLinks(executable);
        if (File.Exists(executable))
        {
            if (Hash(await File.ReadAllBytesAsync(executable, cancellationToken)) != hash)
            {
                throw new DesktopSetupException("Сохранённый EXE изменён вручную. Обратитесь за помощью перед обновлением.");
            }
        }
        else
        {
            new SecureStorage().EnsureProtectedDirectory(Path.GetDirectoryName(executable)!);
            atomicFileWriter.Write(executable, bytes, true);
        }

        return hash;
    }

    private void WriteRecord(ProviderLimitsTrayInstallationRecord record)
    {
        var settings = SettingsPath(paths);
        LunaPrivateProfile.RejectLinks(settings);
        new SecureStorage().EnsureProtectedDirectory(Path.GetDirectoryName(settings)!);
        atomicFileWriter.Write(settings, JsonSerializer.SerializeToUtf8Bytes(record), true);
    }

    public void SetAutoStart(bool enabled)
    {
        if (ReadRecord(paths) is null)
        {
            throw new DesktopSetupException("Сначала установите индикатор лимитов.");
        }
        var previous = ReadOwnedStartup();
        if (enabled)
        {
            var executable = InstalledExecutable(paths);
            var command = "\"" + executable + "\" --limits-tray";
            if (!string.Equals(command, previous, StringComparison.OrdinalIgnoreCase))
            {
                providerLimitsTrayStartup.WriteCommand(command);
            }
        }
        else if (previous is not null)
        {
            providerLimitsTrayStartup.Remove();
        }
    }

    public async Task RemoveAsync(CancellationToken cancellationToken)
    {
        var record = ReadRecord(paths);
        if (record is not null && ReadOwnedStartup() is not null)
        {
            providerLimitsTrayStartup.Remove();
        }

        await ProviderLimitsTraySession.StopAndRemoveAsync(paths, cancellationToken);
        var settings = SettingsPath(paths);
        if (File.Exists(settings))
        {
            File.Delete(settings);
        }

        var directory = Path.GetDirectoryName(settings)!;
        if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
        {
            Directory.Delete(directory);
        }
    }

    public static string InstalledExecutable(DesktopSetupPaths paths)
    {
        var record = ReadRecord(paths) ?? throw new DesktopSetupException("Сначала установите индикатор лимитов.");
        if (!HasVerifiedExecutable(paths, record.Sha256))
        {
            throw new DesktopSetupException("Файлы индикатора недоступны или изменены. Повторите установку индикатора.");
        }

        return ExecutablePath(paths, record.Sha256);
    }

    public static string InstalledSetupExecutable(DesktopSetupPaths paths)
    {
        var record = ReadRecord(paths) ?? throw new DesktopSetupException("Сначала установите индикатор лимитов.");
        var hash = record.SetupSha256 ?? record.Sha256;
        if (!HasVerifiedExecutable(paths, hash))
        {
            throw new DesktopSetupException("Сохранённая копия настроек недоступна или изменена. Откройте свежий CodexCustomProvider.exe.");
        }

        return ExecutablePath(paths, hash);
    }

    private static bool HasVerifiedExecutable(DesktopSetupPaths paths, string hash)
    {
        var executable = ExecutablePath(paths, hash);
        LunaPrivateProfile.RejectLinks(executable);
        return File.Exists(executable) && Hash(File.ReadAllBytes(executable)) == hash;
    }

    private string? ReadOwnedStartup()
    {
        var command = providerLimitsTrayStartup.ReadCommand();
        if (command is null)
        {
            return null;
        }

        var root = Path.GetFullPath(Path.Combine(paths.WorkingDirectory, "application")).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var pattern = "^\"" + Regex.Escape(root) + "[0-9a-f]{64}" + Regex.Escape(Path.DirectorySeparatorChar + "CodexCustomProvider.exe") + "\" --limits-tray$";
        if (!Regex.IsMatch(command, pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
        {
            throw new DesktopSetupException("Настройка автозапуска изменена вручную. Обратитесь за помощью перед её изменением.");
        }

        return command;
    }

    private static ProviderLimitsTrayInstallationRecord? ReadRecord(DesktopSetupPaths paths)
    {
        var settings = SettingsPath(paths);
        LunaPrivateProfile.RejectLinks(settings);
        if (!File.Exists(settings))
        {
            return null;
        }

        try
        {
            var record = JsonSerializer.Deserialize<ProviderLimitsTrayInstallationRecord>(File.ReadAllBytes(settings));
            if (record is { Owner: Ownership, TrayVersion: null or > 0 } && IsHash(record.Sha256) &&
                (record.SetupVersion is null ? record.SetupSha256 is null : IsHash(record.SetupSha256)))
            {
                return record;
            }
        }
        catch (JsonException)
        {
        }

        throw new DesktopSetupException("Установочные данные индикатора изменены вручную. Обратитесь за помощью перед повторной настройкой.");
    }

    private static bool IsHash(string? value)
    {
        return value is not null && Regex.IsMatch(value, "^[0-9a-f]{64}$", RegexOptions.CultureInvariant);
    }

    private static string SettingsPath(DesktopSetupPaths paths)
    {
        return Path.Combine(paths.WorkingDirectory, "tray", "settings.json");
    }

    private static string ExecutablePath(DesktopSetupPaths paths, string hash)
    {
        return Path.Combine(paths.WorkingDirectory, "application", hash, "CodexCustomProvider.exe");
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
